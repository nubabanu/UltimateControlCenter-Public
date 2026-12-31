using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace UltimateControlCenter.Services;

public sealed class SystemWingetUpgradeItem
{
    public string PackageId { get; set; } = "";
    public string Name { get; set; } = "";
    public string InstalledVersion { get; set; } = "";
    public string AvailableVersion { get; set; } = "";
    public string Source { get; set; } = "winget";
    public string Category { get; set; } = "Apps & Utilities";
    public bool IsCompanion { get; set; }
    public string CompanionId { get; set; } = "";
    public string? ExePath { get; set; }
    public string ObservedExeVersion { get; set; } = "";
    public bool IsRunning { get; set; }
    public string RunningNote { get; set; } = "";
    public bool SafeAutoDefault => !IsRunning;
}

public sealed partial class CompanionSetupService
{
    private readonly Lock _sysUpdLock = new();
    private bool _sysUpdJobRunning;
    private volatile bool _sysUpdCancelRequested;
    private string _sysUpdCurrentId = "";
    private string _sysUpdCurrentName = "";
    private int _sysUpdCompleted;
    private int _sysUpdTotal;
    private readonly List<string> _sysUpdLogs = new();
    private readonly List<CompanionInstallResult> _sysUpdResults = new();
    private DateTime? _sysUpdFinishedUtc;

    public static bool IsPythonVenvBelowTargetMinor(string? versionText, int targetMajor = 3, int targetMinor = 15)
    {
        if (string.IsNullOrWhiteSpace(versionText)) return true;
        var m = Regex.Match(versionText.Trim(), @"(\d+)\.(\d+)");
        if (!m.Success) return true;
        if (!int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int maj)) return true;
        if (!int.TryParse(m.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int min)) return true;
        if (maj < targetMajor) return true;
        if (maj == targetMajor && min < targetMinor) return true;
        return false;
    }

    private static string? FindUvExe()
    {
        string gtUv = Path.Combine(ProcessRunner.GameToolsDir, @"tools\uv\uv.exe");
        if (File.Exists(gtUv)) return gtUv;
        string userBinUv = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".local\bin\uv.exe");
        if (File.Exists(userBinUv)) return userBinUv;
        string cargoUv = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".cargo\bin\uv.exe");
        if (File.Exists(cargoUv)) return cargoUv;
        return PcProfileManager.FindOnLivePath("uv.exe");
    }

    private static async Task<string> ProbePythonExecutableVersionAsync(string pythonExe)
    {
        if (string.IsNullOrWhiteSpace(pythonExe) || !File.Exists(pythonExe)) return "";
        try
        {
            var psi = new ProcessStartInfo(pythonExe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("--version");
            using var p = Process.Start(psi);
            if (p == null) return "";
            string outStr = await p.StandardOutput.ReadToEndAsync();
            string errStr = await p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync();
            string combined = (outStr + " " + errStr).Trim();
            var m = Regex.Match(combined, @"(\d+\.\d+(?:\.\d+)?)");
            return m.Success ? m.Groups[1].Value : "";
        }
        catch
        {
            return "";
        }
    }

    /// <summary>
    /// In-place atomic Python 3.15+ &amp; latest librosa/scipy/soundfile Audio Analyzer venv builder/upgrader.
    /// Builds and verifies a fresh staging venv before swapping so an existing working venv is never broken on network drops.
    /// </summary>
    public async Task<object> RebuildOrUpgradeAudioAnalyzerVenvAsync(bool forceRebuild = true)
    {
        var def = BuildDefs().FirstOrDefault(d => d.Id.Equals("audio_analyzer", StringComparison.OrdinalIgnoreCase));
        if (def == null)
            return new { ok = false, message = "Audio Analyzer definition not found." };

        var res = await BuildOrUpgradeAudioAnalyzerVenvCoreAsync(def, forceRebuild);
        InvalidateReadinessCache();
        return new
        {
            ok = res.Ok,
            id = res.Id,
            name = res.Name,
            exitCode = res.ExitCode,
            pythonVersion = DetectInstalledExeVersion(def, def.LocateExe()),
            message = res.Message
        };
    }

    private async Task<CompanionInstallResult> BuildOrUpgradeAudioAnalyzerVenvCoreAsync(Def def, bool forceRebuild)
    {
        string venvDir = Path.Combine(ProcessRunner.GameToolsDir, @"tools\audio-analyzer-venv");
        string venvPy = Path.Combine(venvDir, @"Scripts\python.exe");
        string existingVer = File.Exists(venvPy) ? DetectInstalledExeVersion(def, venvPy) : "";
        bool needsPythonBump = !File.Exists(venvPy) || IsPythonVenvBelowTargetMinor(existingVer, 3, 15);

        string? uvExe = FindUvExe();
        string? sysPy = FindSystemPython3();
        string sysPyVer = !string.IsNullOrEmpty(sysPy) ? await ProbePythonExecutableVersionAsync(sysPy) : "";

        // Ensure Python 3.15+ runtime is present on the PC (either via uv or winget) when installing or upgrading
        if (sysPy == null || IsPythonVenvBelowTargetMinor(sysPyVer, 3, 15))
        {
            if (!string.IsNullOrEmpty(uvExe))
            {
                string uvPyDir = Path.Combine(ProcessRunner.GameToolsDir, @"tools\uv-python");
                Directory.CreateDirectory(uvPyDir);
                AddLog($"[{def.Name}] Installing portable Python 3.15 runtime via uv...");
                _ = await RunStreamedAsync(uvExe, new[] { "python", "install", "3.15", "--install-dir", uvPyDir }, def.Name, 240000);
                sysPy = FindSystemPython3();
                sysPyVer = !string.IsNullOrEmpty(sysPy) ? await ProbePythonExecutableVersionAsync(sysPy) : "";
            }

            if (sysPy == null || IsPythonVenvBelowTargetMinor(sysPyVer, 3, 15))
            {
                string? wg = FindWingetExe();
                if (wg != null)
                {
                    AddLog($"[{def.Name}] Installing/upgrading Python.Python.3.15 via winget...");
                    _ = await RunWingetDirectAsync(wg, "Python.Python.3.15", useWingetSource: true);
                    sysPy = FindSystemPython3();
                    sysPyVer = !string.IsNullOrEmpty(sysPy) ? await ProbePythonExecutableVersionAsync(sysPy) : "";
                }
            }
        }

        if (sysPy == null)
        {
            return new CompanionInstallResult
            {
                Id = def.Id,
                Name = def.Name,
                Ok = false,
                ExitCode = -1,
                Message = "Python 3.15+ not found and winget/uv unavailable — install Python 3.15 from python.org first.",
                OfficialUrl = "https://www.python.org/downloads/"
            };
        }

        bool doAtomicStagingRebuild = !File.Exists(venvPy) || forceRebuild || needsPythonBump;
        string targetBuildDir = doAtomicStagingRebuild && File.Exists(venvPy)
            ? Path.Combine(ProcessRunner.GameToolsDir, @"tools\audio-analyzer-venv-staging")
            : venvDir;
        string targetBuildPy = Path.Combine(targetBuildDir, @"Scripts\python.exe");

        Directory.CreateDirectory(Path.GetDirectoryName(venvDir)!);
        if (targetBuildDir != venvDir && Directory.Exists(targetBuildDir))
        {
            try { Directory.Delete(targetBuildDir, recursive: true); } catch { }
        }

        if (!File.Exists(targetBuildPy))
        {
            AddLog($"[{def.Name}] Creating isolated Python {sysPyVer} venv at {targetBuildDir}...");
            int vExit;
            if (!string.IsNullOrEmpty(uvExe))
            {
                vExit = await RunStreamedAsync(uvExe, new[] { "venv", targetBuildDir, "--python", sysPy, "--seed" }, def.Name, 120000);
                if (vExit != 0 || !File.Exists(targetBuildPy))
                    vExit = await RunStreamedAsync(sysPy, new[] { "-m", "venv", targetBuildDir }, def.Name, 120000);
            }
            else
            {
                vExit = await RunStreamedAsync(sysPy, new[] { "-m", "venv", targetBuildDir }, def.Name, 120000);
            }

            if (vExit != 0 || !File.Exists(targetBuildPy))
            {
                return new CompanionInstallResult
                {
                    Id = def.Id,
                    Name = def.Name,
                    Ok = false,
                    ExitCode = vExit,
                    Message = "Failed to create Python 3.15 venv.",
                    OfficialUrl = def.Url
                };
            }
        }

        AddLog($"[{def.Name}] Installing/upgrading latest librosa, soundfile, scipy & numpy wheels...");
        int pExit;
        if (!string.IsNullOrEmpty(uvExe))
        {
            pExit = await RunStreamedAsync(uvExe, new[] { "pip", "install", "--python", targetBuildPy, "--upgrade", "librosa", "soundfile", "numpy", "scipy" }, def.Name, 360000);
            if (pExit != 0)
                pExit = await RunStreamedAsync(targetBuildPy, new[] { "-m", "pip", "install", "--disable-pip-version-check", "--upgrade", "--prefer-binary", "librosa", "soundfile", "numpy" }, def.Name, 360000);
        }
        else
        {
            pExit = await RunStreamedAsync(targetBuildPy, new[] { "-m", "pip", "install", "--disable-pip-version-check", "--upgrade", "--prefer-binary", "librosa", "soundfile", "numpy" }, def.Name, 360000);
        }

        if (pExit != 0)
        {
            return new CompanionInstallResult
            {
                Id = def.Id,
                Name = def.Name,
                Ok = false,
                ExitCode = pExit,
                Message = $"Audio Analyzer package upgrade failed (exit {pExit}). Existing venv kept intact.",
                OfficialUrl = def.Url
            };
        }

        EnsureAudioAnalyzerScript();
        int testExit = await RunStreamedAsync(
            targetBuildPy,
            new[] { "-X", "utf8", "-c", "import sys, librosa, soundfile, numpy; print('AUDIO_ANALYZER_READY', sys.version.split()[0], librosa.__version__)" },
            def.Name,
            60000);
        if (testExit != 0)
        {
            if (targetBuildDir != venvDir && Directory.Exists(targetBuildDir))
                try { Directory.Delete(targetBuildDir, recursive: true); } catch { }
            return new CompanionInstallResult
            {
                Id = def.Id,
                Name = def.Name,
                Ok = false,
                ExitCode = testExit,
                Message = "Audio Analyzer import verification failed on staging venv; kept previous venv untouched.",
                OfficialUrl = def.Url
            };
        }

        // Write exact patch version (e.g. 3.15.3) into pyvenv.cfg if uv wrote short 3.15
        string exactPyVer = await ProbePythonExecutableVersionAsync(targetBuildPy);
        string cfgPath = Path.Combine(targetBuildDir, "pyvenv.cfg");
        if (!string.IsNullOrEmpty(exactPyVer) && File.Exists(cfgPath))
        {
            try
            {
                var cfgLines = File.ReadAllLines(cfgPath).Select(ln =>
                    ln.StartsWith("version_info", StringComparison.OrdinalIgnoreCase)
                        ? $"version_info = {exactPyVer}"
                        : ln).ToArray();
                File.WriteAllLines(cfgPath, cfgLines, new UTF8Encoding(false));
            }
            catch { }
        }

        File.WriteAllText(Path.Combine(targetBuildDir, ".ucc_ready"), DateTime.UtcNow.ToString("o"), new UTF8Encoding(false));

        // Atomic swap if built in staging directory
        if (targetBuildDir != venvDir)
        {
            string oldBackupDir = venvDir + "-prev";
            try
            {
                if (Directory.Exists(oldBackupDir))
                    Directory.Delete(oldBackupDir, recursive: true);
                if (Directory.Exists(venvDir))
                    Directory.Move(venvDir, oldBackupDir);
                Directory.Move(targetBuildDir, venvDir);
                if (Directory.Exists(oldBackupDir))
                    try { Directory.Delete(oldBackupDir, recursive: true); } catch { }
            }
            catch (Exception swapEx)
            {
                if (!Directory.Exists(venvDir) && Directory.Exists(oldBackupDir))
                    try { Directory.Move(oldBackupDir, venvDir); } catch { }
                return new CompanionInstallResult
                {
                    Id = def.Id,
                    Name = def.Name,
                    Ok = false,
                    ExitCode = -1,
                    Message = $"Could not swap active venv (a python process may be locked): {swapEx.Message}",
                    OfficialUrl = def.Url
                };
            }
        }

        string finalVer = string.IsNullOrEmpty(exactPyVer) ? (string.IsNullOrEmpty(sysPyVer) ? "3.15" : sysPyVer) : exactPyVer;
        UnifiedChangeLedger.RecordChange(
            "Audio Analyzer Venv Upgrade",
            venvDir,
            string.IsNullOrEmpty(existingVer) ? "none" : existingVer,
            $"Python {finalVer} + latest librosa");

        return new CompanionInstallResult
        {
            Id = def.Id,
            Name = def.Name,
            Ok = true,
            ExitCode = 0,
            Message = $"Audio Analyzer venv ready on Python {finalVer} with latest librosa, scipy & soundfile!",
            OfficialUrl = def.Url
        };
    }

    // =========================================================================
    // ALL-PC WINDOWS SOFTWARE UPDATER (WINGET UPGRADE ACROSS EVERY INSTALLED APP)
    // =========================================================================
    private static readonly Regex WingetSeparatorRx = new(@"^-{12,}$", RegexOptions.Compiled);
    private static readonly Regex WingetPackageIdTokenRx = new(@"^(?:[A-Za-z0-9][A-Za-z0-9._+-]*\.[A-Za-z0-9._+-]+|[A-Z0-9]{12}|ARP\\[A-Za-z0-9\\._+-]+)$", RegexOptions.Compiled);
    private static readonly Regex WingetVersionTokenRx = new(@"^(?:v?\d[\w.+~-]*|\d{4}\.\d[\w.+~-]*)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static List<SystemWingetUpgradeItem> ParseAllWingetUpgradeRows(
        string? rawOutput,
        IReadOnlyDictionary<string, (string Id, string Category)>? companionByWingetId = null,
        ISet<string>? runningProcessNames = null)
    {
        var items = new List<SystemWingetUpgradeItem>();
        if (string.IsNullOrWhiteSpace(rawOutput)) return items;

        var lines = rawOutput
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => Regex.Replace(l, @"\x1B\[[0-9;]*[A-Za-z]", "").TrimEnd())
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .ToList();

        int sepIdx = lines.FindIndex(l => WingetSeparatorRx.IsMatch(l.Trim()));
        int startIdx = sepIdx >= 0 ? sepIdx + 1 : 0;
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = startIdx; i < lines.Count; i++)
        {
            string line = lines[i].Trim();
            if (line.Length < 12) continue;
            if (WingetSeparatorRx.IsMatch(line)) continue;

            var tokens = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 4) continue;

            string source = "winget";
            int availIdx = tokens.Length - 1;
            if (tokens[^1].Equals("winget", StringComparison.OrdinalIgnoreCase)
                || tokens[^1].Equals("msstore", StringComparison.OrdinalIgnoreCase))
            {
                source = tokens[^1].ToLowerInvariant();
                availIdx = tokens.Length - 2;
            }

            if (availIdx < 2) continue;
            string availVer = tokens[availIdx].Trim();
            if (!WingetVersionTokenRx.IsMatch(availVer)) continue;

            // Locate PackageId token scanning left from AvailableVersion (handles multi-word InstalledVersion like '< 175.4.0' or 'Unbekannt')
            int pkgIdx = -1;
            for (int t = availIdx - 1; t >= 1; t--)
            {
                string cand = tokens[t].Trim();
                if (cand is "<" or ">" or "Unknown" or "Unbekannt" or "Bilinmiyor") continue;
                // Skip pure numeric versions directly adjacent to availVer when searching for Publisher.Package ID
                if (t == availIdx - 1 && Regex.IsMatch(cand, @"^v?\d+(?:\.\d+)+[\w+-]*$", RegexOptions.IgnoreCase))
                    continue;
                if (WingetPackageIdTokenRx.IsMatch(cand) && !Regex.IsMatch(cand, @"^\d+(?:\.\d+)+$"))
                {
                    pkgIdx = t;
                    break;
                }
            }

            if (pkgIdx < 1) continue;

            string pkgId = tokens[pkgIdx].Trim();
            if (pkgId.StartsWith("ARP\\", StringComparison.OrdinalIgnoreCase)) continue;
            if (!seenIds.Add(pkgId)) continue;

            string displayName = string.Join(' ', tokens[..pkgIdx]).Trim();
            string rawInstalled = string.Join(' ', tokens[(pkgIdx + 1)..availIdx]).Trim();
            bool hasLessThanPrefix = rawInstalled.StartsWith('<');
            string installedVer = hasLessThanPrefix
                ? "< " + rawInstalled.TrimStart('<', ' ')
                : rawInstalled;
            if (string.IsNullOrWhiteSpace(installedVer)) installedVer = "Unknown";
            if (!hasLessThanPrefix && string.Equals(installedVer, availVer, StringComparison.OrdinalIgnoreCase)) continue;

            bool isComp = false;
            string compId = "";
            string cat;
            if (companionByWingetId != null && companionByWingetId.TryGetValue(pkgId, out var compMeta))
            {
                isComp = true;
                compId = compMeta.Id;
                cat = $"UCC Companion ({compMeta.Category})";
            }
            else
            {
                cat = ClassifyWingetPackageCategory(pkgId, displayName);
            }

            var (isRunning, runningNote) = DetectIfWingetTargetRunning(pkgId, displayName, runningProcessNames);

            items.Add(new SystemWingetUpgradeItem
            {
                PackageId = pkgId,
                Name = displayName,
                InstalledVersion = installedVer,
                AvailableVersion = availVer,
                Source = source,
                Category = cat,
                IsCompanion = isComp,
                CompanionId = compId,
                IsRunning = isRunning,
                RunningNote = runningNote
            });
        }

        return items
            .OrderByDescending(x => x.IsCompanion)
            .ThenBy(x => x.IsRunning)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string ClassifyWingetPackageCategory(string pkgId, string name)
    {
        string combined = $"{pkgId} {name}".ToLowerInvariant();
        if (combined.Contains("steam") || combined.Contains("epicgames") || combined.Contains("electronicarts")
            || combined.Contains("ubisoft") || combined.Contains("gog") || combined.Contains("playnite")
            || combined.Contains("heroic") || combined.Contains("xbox") || combined.Contains("gameinput")
            || combined.Contains("riot") || combined.Contains("battlenet"))
            return "Gaming & Launchers";

        if (combined.Contains("dotnet") || combined.Contains("vcredist") || combined.Contains("directx")
            || combined.Contains("webview2") || combined.Contains("driver") || combined.Contains("amd")
            || combined.Contains("nvidia") || combined.Contains("intel") || combined.Contains("occt")
            || combined.Contains("hwinfo") || combined.Contains("cpuz") || combined.Contains("gpuz"))
            return "Runtimes, Drivers & Hardware";

        if (combined.Contains("python") || combined.Contains("nodejs") || combined.Contains("git")
            || combined.Contains("cmake") || combined.Contains("vscode") || combined.Contains("visualstudio")
            || combined.Contains("anaconda") || combined.Contains("unsloth") || combined.Contains("openai")
            || combined.Contains("ollama") || combined.Contains("docker") || combined.Contains("terminal")
            || combined.Contains("just") || combined.Contains("graphviz"))
            return "Dev, CLI & AI Tools";

        if (combined.Contains("chrome") || combined.Contains("firefox") || combined.Contains("edge")
            || combined.Contains("brave") || combined.Contains("vivaldi") || combined.Contains("zen")
            || combined.Contains("discord") || combined.Contains("slack") || combined.Contains("teams")
            || combined.Contains("telegram") || combined.Contains("whatsapp") || combined.Contains("outlook"))
            return "Browsers & Communication";

        if (combined.Contains("vlc") || combined.Contains("mpv") || combined.Contains("kodi")
            || combined.Contains("jellyfin") || combined.Contains("codec") || combined.Contains("spotify")
            || combined.Contains("qobuz") || combined.Contains("obs") || combined.Contains("blender")
            || combined.Contains("gimp") || combined.Contains("acrobat") || combined.Contains("adobe"))
            return "Media, Audio & Creative";

        return "Apps & Utilities";
    }

    internal static (bool IsRunning, string Note) DetectIfWingetTargetRunning(string pkgId, string name, ISet<string>? runningProcs)
    {
        if (pkgId.Contains("UltimateControlCenter", StringComparison.OrdinalIgnoreCase))
            return (true, "Use UCC's In-App Self-Updater instead");

        if (runningProcs == null || runningProcs.Count == 0) return (false, "");

        (string Pattern, string ProcName, string Label)[] guards =
        {
            ("Microsoft.WindowsTerminal", "WindowsTerminal", "Windows Terminal is currently open"),
            ("Discord.Discord", "Discord", "Discord is currently running"),
            ("Mozilla.Firefox", "firefox", "Firefox is currently open"),
            ("Google.Chrome", "chrome", "Chrome is currently open"),
            ("Brave.Brave", "brave", "Brave is currently open"),
            ("Microsoft.Edge", "msedge", "Edge is currently open"),
            ("shinchiro.mpv", "mpv", "mpv is currently playing or open"),
            ("VideoLAN.VLC", "vlc", "VLC is currently playing or open"),
            ("Valve.Steam", "steam", "Steam is currently running"),
            ("OBSProject.OBSStudio", "obs64", "OBS Studio is currently running"),
            ("Microsoft.VisualStudioCode", "Code", "VS Code is currently open"),
            ("EpicGames.EpicGamesLauncher", "EpicGamesLauncher", "Epic Games Launcher is running"),
            ("Guru3D.RTSS", "RTSS", "RTSS is open"),
            ("REALiX.HWiNFO", "HWiNFO64", "HWiNFO is open"),
            ("Adobe.Acrobat", "Acrobat", "Adobe Acrobat is currently open")
        };

        foreach (var g in guards)
        {
            if (pkgId.Contains(g.Pattern, StringComparison.OrdinalIgnoreCase) && runningProcs.Contains(g.ProcName))
                return (true, g.Label);
        }

        string tail = pkgId.Contains('.') ? pkgId[(pkgId.LastIndexOf('.') + 1)..] : pkgId;
        if (tail.Length >= 4 && runningProcs.Contains(tail))
            return (true, $"{name} ({tail}.exe) is currently running");

        return (false, "");
    }

    private static HashSet<string> CaptureRunningProcessNamesFast()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var p in Process.GetProcesses())
            {
                try { if (!string.IsNullOrEmpty(p.ProcessName)) set.Add(p.ProcessName); }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }
        }
        catch { }
        return set;
    }

    public async Task<object> ScanAllSystemWingetUpgradesAsync(bool forceRefresh = false)
    {
        var report = await Task.Run(() => ReadOffers(forceRefresh));
        var parsed = DescribePackageRows(report);
        return new
        {
            ok = true, scanStatus = report.Status, report.CheckedAtUtc, report.Message,
            wingetAvailable = report.Status != "missing",
            scannedAt = report.CheckedAtUtc.ToLocalTime().ToString("HH:mm:ss"),
            totalCount = parsed.Count, safeCount = parsed.Count(x => x.SafeAutoDefault),
            companionCount = parsed.Count(x => x.IsCompanion),
            runningCount = parsed.Count(x => x.IsRunning), items = parsed, job = GetSystemWingetUpdateJobStatus()
        };
    }

    private List<SystemWingetUpgradeItem> DescribePackageRows(CompanionReview.Report report)
    {
        var defs = BuildDefs().Where(d => !string.IsNullOrWhiteSpace(d.WingetId))
            .GroupBy(d => d.WingetId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var running = CaptureRunningProcessNamesFast();
        return report.Rows.Where(x => x.Source == "winget").Select(x =>
        {
            defs.TryGetValue(x.Id, out var companion);
            var (open, note) = DetectIfWingetTargetRunning(x.Id, x.Name, running);
            string? exe = companion?.LocateExe();
            if (!string.IsNullOrEmpty(exe) && running.Contains(Path.GetFileNameWithoutExtension(exe)))
                (open, note) = (true, "The selected executable is running.");
            return new SystemWingetUpgradeItem
            {
                PackageId = x.Id, Name = x.Name, InstalledVersion = x.Installed, AvailableVersion = x.Offered,
                Source = x.Source, Category = companion?.Category ?? ClassifyWingetPackageCategory(x.Id, x.Name),
                ExePath = exe, ObservedExeVersion = SelectedFileVersion(exe),
                IsCompanion = companion != null, CompanionId = companion?.Id ?? "", IsRunning = open, RunningNote = note
            };
        }).OrderByDescending(x => x.IsCompanion).ThenBy(x => x.IsRunning).ThenBy(x => x.Name).ToList();
    }

    public object GetSystemWingetUpdateJobStatus()
    {
        lock (_sysUpdLock)
        {
            int pct = _sysUpdTotal > 0 ? Math.Clamp((int)Math.Round(_sysUpdCompleted * 100.0 / _sysUpdTotal), 0, 100) : 0;
            return new
            {
                running = _sysUpdJobRunning,
                currentPackageId = _sysUpdCurrentId,
                currentName = _sysUpdCurrentName,
                completed = _sysUpdCompleted,
                total = _sysUpdTotal,
                pct,
                logs = _sysUpdLogs.TakeLast(40).ToList(),
                results = _sysUpdResults.ToList(),
                lastFinishedUtc = _sysUpdFinishedUtc
            };
        }
    }

    public object CancelSystemWingetUpdateJob()
    {
        lock (_sysUpdLock)
        {
            if (!_sysUpdJobRunning)
                return new { ok = true, message = "No system app update job is currently running." };
            _sysUpdCancelRequested = true;
            _sysUpdLogs.Add("Cancellation requested — stopping after current installer finishes...");
        }
        return new { ok = true, message = "Stopping system update queue after current package finishes." };
    }

    internal async Task<object> StartSystemWingetUpdateJobAsync(List<CompanionReview.Approval> approved, bool includeRunning = false)
    {
        if (approved.Count == 0) return new { ok = false, message = "Review package versions first." };
        string? wg = FindWingetExe();
        if (wg == null) return new { ok = false, message = "WinGet unavailable." };
        var report = await Task.Run(() => ReadOffers(true));
        if (report.Status != "ok") return new { ok = false, message = report.Message };
        var available = DescribePackageRows(report);
        var queue = new List<SystemWingetUpgradeItem>();
        foreach (var choice in approved)
        {
            var row = available.SingleOrDefault(x => x.PackageId.Equals(choice.Id, StringComparison.OrdinalIgnoreCase));
            if (row == null || choice.Id.Contains("UltimateControlCenter", StringComparison.OrdinalIgnoreCase) ||
                !CompanionReview.SameExecutable(choice, row.ExePath, row.ObservedExeVersion) ||
                CompanionReview.Decision(choice.Id, choice.Installed, choice.Offered, row.PackageId,
                    row.InstalledVersion, row.AvailableVersion, row.IsRunning && (!includeRunning || row.IsCompanion)) != "ready")
                return new { ok = false, message = $"{choice.Id} changed or is running. Please rescan. No updates started." };
            queue.Add(row);
        }
        lock (_sysUpdLock)
        {
            if (_sysUpdJobRunning) return new { ok = false, message = "An update is already active." };
            _sysUpdJobRunning = true;
            _sysUpdCancelRequested = false;
            _sysUpdCurrentId = queue[0].PackageId;
            _sysUpdCurrentName = queue[0].Name;
            _sysUpdCompleted = 0;
            _sysUpdTotal = queue.Count;
            _sysUpdLogs.Clear();
            _sysUpdResults.Clear();
            _sysUpdLogs.Add($"Starting silent winget upgrade queue for {queue.Count} Windows app(s)...");
        }

        _ = Task.Run(async () =>
        {
            try
            {
                for (int i = 0; i < queue.Count; i++)
                {
                    if (_sysUpdCancelRequested) break;
                    var item = queue[i];
                    lock (_sysUpdLock)
                    {
                        _sysUpdCurrentId = item.PackageId;
                        _sysUpdCurrentName = item.Name;
                        _sysUpdLogs.Add($"[{i + 1}/{queue.Count}] Upgrading {item.Name} ({item.InstalledVersion} -> {item.AvailableVersion})...");
                    }

                    var tool = item.IsCompanion ? BuildDefs().FirstOrDefault(d => d.Id == item.CompanionId) : null;
                    var (exit, ok, msg, packageOk, exeOk) = await ApplyVerifiedPackageAsync(wg, approved[i], item.PackageId, item.Name, includeRunning, tool);
                    if (packageOk)
                    {
                        UnifiedChangeLedger.RecordChange(
                            "Windows Software Updater",
                            $"{item.Name} ({item.PackageId})",
                            item.InstalledVersion,
                            item.AvailableVersion);
                    }

                    lock (_sysUpdLock)
                    {
                        _sysUpdCompleted = i + 1;
                        _sysUpdResults.Add(new CompanionInstallResult
                        {
                            Id = item.PackageId,
                            Name = item.Name,
                            PackageVerified = packageOk,
                            ExecutableVerified = exeOk,
                            Ok = ok,
                            ExitCode = exit,
                            Message = msg
                        });
                        _sysUpdLogs.Add((ok ? "OK: " : "WARN: ") + msg);
                    }
                }
            }
            finally
            {
                lock (_sysUpdLock)
                {
                    _sysUpdJobRunning = false;
                    _sysUpdCurrentId = "";
                    _sysUpdCurrentName = "";
                    _sysUpdFinishedUtc = DateTime.UtcNow;
                    _lastPackages = null;
                    _sysUpdLogs.Add("Windows software update queue finished.");
                }
                InvalidateReadinessCache();
            }
        });

        return new
        {
            ok = true,
            started = true,
            count = queue.Count,
            message = $"Started background Windows app update queue for {queue.Count} package(s).",
            job = GetSystemWingetUpdateJobStatus()
        };
    }

    private async Task<(int ExitCode, string LastLine)> RunWingetOneSystemPkgAsync(string wingetExe, string packageId, string version)
    {
        var psi = new ProcessStartInfo
        {
            FileName = wingetExe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8
        };
        psi.ArgumentList.Add("upgrade");
        psi.ArgumentList.Add("--id");
        psi.ArgumentList.Add(packageId);
        psi.ArgumentList.Add("--exact");
        psi.ArgumentList.Add("--silent");
        psi.ArgumentList.Add("--version");
        psi.ArgumentList.Add(version);
        psi.ArgumentList.Add("--source");
        psi.ArgumentList.Add("winget");
        psi.ArgumentList.Add("--accept-source-agreements");
        psi.ArgumentList.Add("--accept-package-agreements");
        psi.ArgumentList.Add("--disable-interactivity");

        using var proc = Process.Start(psi);
        if (proc == null) return (-1, "Could not start winget.exe");

        string lastLine = "";
        async Task PumpAsync(StreamReader reader)
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                string trimmed = Regex.Replace(line, @"[\r\x00-\x1F]", "").Trim();
                if (trimmed.Length < 3 || trimmed.All(c => c is '-' or '\\' or '|' or '/' or '█' or '░' or '▒' or ' ')) continue;
                lastLine = trimmed.Length > 140 ? trimmed[..140] : trimmed;
                lock (_sysUpdLock)
                {
                    _sysUpdLogs.Add($"[{packageId}] {lastLine}");
                    if (_sysUpdLogs.Count > 160) _sysUpdLogs.RemoveRange(0, 40);
                }
            }
        }

        var tOut = PumpAsync(proc.StandardOutput);
        var tErr = PumpAsync(proc.StandardError);
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        try
        {
            await proc.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            return (-2, "Timed out after 6 minutes");
        }
        await Task.WhenAll(tOut, tErr);
        return (proc.ExitCode, lastLine);
    }
}
