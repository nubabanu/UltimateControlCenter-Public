using System.Globalization;
using System.Text.RegularExpressions;

namespace UltimateControlCenter.Services;

public sealed partial class UniversalCleanupService
{
    private static readonly Regex FriendExeSlugRx = new(@"^UltimateControlCenter-v[\d.]+-(For-[A-Za-z0-9-]+|Clean-Friend-AllInOne)\.exe$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// Enumerates superseded release artifacts inside ControlCenter\dist while strictly protecting:
    /// - The newest Clean-Friend-Portable.zip (and any matching current AppVersionInfo.DisplayVersion),
    /// - The newest For-&lt;Friend&gt;.exe per friend slug (and any matching current AppVersionInfo.DisplayVersion),
    /// - The newest WDSI-PreClearance-Manifest-v*.json (and current AppVersionInfo.DisplayVersion),
    /// - SHA256SUMS.txt.
    /// </summary>
    public static List<FileInfo> EnumerateSupersededDistFiles(string distDir)
    {
        var old = new List<FileInfo>();
        if (string.IsNullOrWhiteSpace(distDir) || !Directory.Exists(distDir)) return old;

        string currentTag = AppVersionInfo.DisplayVersion; // e.g. v10.48.0
        var di = new DirectoryInfo(distDir);

        // 1. Old Portable ZIPs (keep newest + current version tag)
        var zips = di.GetFiles("UltimateControlCenter-*.zip")
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .ToList();
        for (int i = 0; i < zips.Count; i++)
        {
            if (i == 0) continue;
            if (zips[i].Name.Contains($"-{currentTag}-", StringComparison.OrdinalIgnoreCase)) continue;
            old.Add(zips[i]);
        }

        // 2. Old All-in-One Friend EXEs grouped per friend slug (keep newest per friend + current version tag)
        var exes = di.GetFiles("UltimateControlCenter-*.exe");
        foreach (var grp in exes.GroupBy(f =>
        {
            var m = FriendExeSlugRx.Match(f.Name);
            return m.Success ? m.Groups[1].Value.ToLowerInvariant() : "other";
        }))
        {
            var ordered = grp.OrderByDescending(f => f.LastWriteTimeUtc).ToList();
            for (int i = 0; i < ordered.Count; i++)
            {
                if (i == 0) continue;
                if (ordered[i].Name.Contains($"-{currentTag}-", StringComparison.OrdinalIgnoreCase)) continue;
                old.Add(ordered[i]);
            }
        }

        // 3. Old WDSI Pre-Clearance manifests & .json.prev backups (keep newest + current version tag)
        var manifests = di.GetFiles("WDSI-PreClearance-Manifest-*.json")
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .ToList();
        for (int i = 0; i < manifests.Count; i++)
        {
            if (i == 0) continue;
            if (manifests[i].Name.Contains($"-{currentTag}.json", StringComparison.OrdinalIgnoreCase)) continue;
            old.Add(manifests[i]);
        }

        foreach (var prev in di.GetFiles("*.json.prev"))
            old.Add(prev);

        return old;
    }

    /// <summary>
    /// Enumerates deprecated older LocalAI models ONLY when their modern successor is already installed on disk,
    /// so friends who have not yet downloaded the new model never lose their active fallback!
    /// </summary>
    public static List<string> EnumerateSupersededLocalAiPaths(string localAiDir)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(localAiDir) || !Directory.Exists(localAiDir)) return result;

        // 1. semantic-e5-small is superseded once semantic-bge-m3/model_quantized.onnx + tokenizer.json exist
        string bgeOnnx = Path.Combine(localAiDir, "semantic-bge-m3", "model_quantized.onnx");
        string bgeTok = Path.Combine(localAiDir, "semantic-bge-m3", "tokenizer.json");
        string legacyE5Dir = Path.Combine(localAiDir, "semantic-e5-small");
        if (File.Exists(bgeOnnx) && File.Exists(bgeTok) && Directory.Exists(legacyE5Dir))
        {
            result.Add(legacyE5Dir);
        }

        // 2. ggml-base.bin is superseded once ggml-large*.bin exists in whisper-cpp\models or LocalAI\whisper
        string whisperModelsDir = Path.Combine(localAiDir, "whisper-cpp", "models");
        string legacyWhisperDir = Path.Combine(localAiDir, "whisper");
        bool hasLargeInModels = Directory.Exists(whisperModelsDir)
            && Directory.EnumerateFiles(whisperModelsDir, "ggml-large*.bin", SearchOption.TopDirectoryOnly)
                .Any(f => new FileInfo(f).Length > 100L * 1024 * 1024);
        bool hasLargeInWhisper = Directory.Exists(legacyWhisperDir)
            && Directory.EnumerateFiles(legacyWhisperDir, "ggml-large*.bin", SearchOption.TopDirectoryOnly)
                .Any(f => new FileInfo(f).Length > 100L * 1024 * 1024);
        if (hasLargeInModels)
        {
            if (Directory.Exists(legacyWhisperDir))
                result.Add(legacyWhisperDir);

            string legacyBaseBin = Path.Combine(whisperModelsDir, "ggml-base.bin");
            if (File.Exists(legacyBaseBin))
                result.Add(legacyBaseBin);
        }
        else if (hasLargeInWhisper)
        {
            // Never remove LocalAI\whisper itself when it hosts the active ggml-large*.bin — only remove ggml-base.bin
            string legacyBaseInWhisper = Path.Combine(legacyWhisperDir, "ggml-base.bin");
            if (File.Exists(legacyBaseInWhisper))
                result.Add(legacyBaseInWhisper);
        }

        return result;
    }

    /// <summary>
    /// Enumerates stale Debug and older .NET TargetFramework (e.g. net8.0, net9.0, net10.0) build directories
    /// under src\bin, src\obj, tests\...\bin, and tests\...\obj while keeping active Release\&lt;currentTfm&gt; untouched.
    /// </summary>
    public static List<string> EnumerateStaleDotnetBuildDirs(string controlCenterRoot, int? activeDotnetMajorOverride = null)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(controlCenterRoot) || !Directory.Exists(controlCenterRoot)) return result;

        int activeMajor = activeDotnetMajorOverride ?? Environment.Version.Major;
        string activeTfmPrefix = "net" + activeMajor.ToString(CultureInfo.InvariantCulture) + ".";

        string[] buildParents =
        {
            Path.Combine(controlCenterRoot, "src", "bin"),
            Path.Combine(controlCenterRoot, "src", "obj"),
            Path.Combine(controlCenterRoot, "tests", "UltimateControlCenter.Tests", "bin"),
            Path.Combine(controlCenterRoot, "tests", "UltimateControlCenter.Tests", "obj")
        };

        foreach (var parent in buildParents)
        {
            if (!Directory.Exists(parent)) continue;

            string debugDir = Path.Combine(parent, "Debug");
            if (Directory.Exists(debugDir))
                result.Add(debugDir);

            string releaseDir = Path.Combine(parent, "Release");
            if (Directory.Exists(releaseDir))
            {
                try
                {
                    foreach (var sub in Directory.EnumerateDirectories(releaseDir, "net*"))
                    {
                        string leaf = Path.GetFileName(sub);
                        if (!leaf.StartsWith(activeTfmPrefix, StringComparison.OrdinalIgnoreCase))
                            result.Add(sub);
                    }
                }
                catch { }
            }
        }

        return result;
    }
}
