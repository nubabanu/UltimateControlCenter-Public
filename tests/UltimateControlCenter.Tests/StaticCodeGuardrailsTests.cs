using System.Text.RegularExpressions;
using Xunit;

namespace UltimateControlCenter.Tests;

/// <summary>
/// Compile/Test-time Static Code Guardrails that block known regression classes
/// (Win11 WAVE_MAPPER BadDeviceId, 6ch WasapiOut WaveFormat mismatch, per-request HttpClient leaks,
/// and invalid BreezeIcon references) BEFORE code can ever ship!
/// </summary>
public sealed class StaticCodeGuardrailsTests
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
        throw new DirectoryNotFoundException("Could not locate ControlCenter repo root from test directory.");
    }

    [Fact]
    public void Guardrail_NoBareNewWaveOutEventWithoutExplicitDeviceNumber()
    {
        string srcDir = Path.Combine(FindRepoRoot(), "src");
        var violations = new List<string>();
        var rx = new Regex(@"\bnew\s+WaveOutEvent\s*\(\s*\)(?!\s*\{\s*DeviceNumber\b)", RegexOptions.Compiled);

        foreach (var file in Directory.EnumerateFiles(srcDir, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains(@"\obj\") || file.Contains(@"\bin\")) continue;
            var lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = StripLineComment(lines[i]);
                if (rx.IsMatch(line))
                    violations.Add($"{Path.GetFileName(file)}:{i + 1}: {line.Trim()}");
            }
        }

        Assert.True(violations.Count == 0,
            "Banned Win11 WAVE_MAPPER bug pattern detected (new WaveOutEvent() without explicit DeviceNumber — use WasapiOut Shared MixFormat primary!):\n" +
            string.Join("\n", violations));
    }

    [Fact]
    public void Guardrail_NoHardcodedIeeeFloatWaveFormatFedIntoWasapiOut()
    {
        string srcDir = Path.Combine(FindRepoRoot(), "src", "Services");
        var violations = new List<string>();
        var rx = new Regex(@"RawSourceWaveStream\s*\([^;\r\n]*WaveFormat\.CreateIeeeFloatWaveFormat", RegexOptions.Compiled);

        foreach (var file in Directory.EnumerateFiles(srcDir, "*.cs"))
        {
            string text = File.ReadAllText(file);
            if (!text.Contains("new WasapiOut(", StringComparison.Ordinal)) continue;
            var lines = text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = StripLineComment(lines[i]);
                if (rx.IsMatch(line))
                    violations.Add($"{Path.GetFileName(file)}:{i + 1}: {line.Trim()}");
            }
        }

        Assert.True(violations.Count == 0,
            "Passing synthetic WaveFormat.CreateIeeeFloatWaveFormat(...) into WasapiOut fails on 6ch/7.1 WaveFormatExtensible endpoints — synthesize directly in dev.AudioClient.MixFormat!\n" +
            string.Join("\n", violations));
    }

    [Fact]
    public void Guardrail_NoPerRequestNewHttpClientOutsideStaticFields()
    {
        string srcDir = Path.Combine(FindRepoRoot(), "src");
        var violations = new List<string>();
        var rxNewClient = new Regex(@"\bnew\s+HttpClient\b", RegexOptions.Compiled);
        var rxUsingHttpClient = new Regex(@"\busing\s+(?:var\s+\w+\s*=\s*new\s+HttpClient\b|\(\s*(?:var|HttpClient)\s+\w+\s*=\s*new\s+HttpClient\b)", RegexOptions.Compiled);

        foreach (var file in Directory.EnumerateFiles(srcDir, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains(@"\obj\") || file.Contains(@"\bin\")) continue;
            var lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = StripLineComment(lines[i]);
                if (rxUsingHttpClient.IsMatch(line))
                {
                    violations.Add($"{Path.GetFileName(file)}:{i + 1} (disposing per-call HttpClient): {line.Trim()}");
                    continue;
                }
                if (!rxNewClient.IsMatch(line)) continue;
                bool isLongLivedOrFactory = line.Contains("static ", StringComparison.Ordinal)
                    || line.Contains("IHttpClientFactory", StringComparison.Ordinal)
                    || line.Contains("AddHttpClient", StringComparison.Ordinal);
                if (!isLongLivedOrFactory)
                {
                    // Check up to 12 preceding lines for a static HttpClient factory method or DI registration
                    for (int back = Math.Max(0, i - 12); back < i; back++)
                    {
                        if (lines[back].Contains("static HttpClient ", StringComparison.Ordinal)
                            || lines[back].Contains("static readonly HttpClient", StringComparison.Ordinal)
                            || lines[back].Contains("AddHttpClient", StringComparison.Ordinal))
                        {
                            isLongLivedOrFactory = true;
                            break;
                        }
                    }
                }
                if (!isLongLivedOrFactory)
                    violations.Add($"{Path.GetFileName(file)}:{i + 1}: {line.Trim()}");
            }
        }

        Assert.True(violations.Count == 0,
            "Socket-exhaustion risk: per-call `new HttpClient` or disposed HttpClient detected (use shared `static readonly HttpClient` with SocketsHttpHandler or DI `IHttpClientFactory`!):\n" +
            string.Join("\n", violations));
    }

    [Fact]
    public void Guardrail_AllStaticBreezeIconNamesExistInBreezeIconVue()
    {
        string uiDir = Path.Combine(FindRepoRoot(), "ui-src", "src");
        string iconFile = Path.Combine(uiDir, "components", "BreezeIcon.vue");
        Assert.True(File.Exists(iconFile), "BreezeIcon.vue not found");

        string iconSrc = File.ReadAllText(iconFile);
        var defined = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in Regex.Matches(iconSrc, @"name\s*===\s*'([^']+)'"))
            defined.Add(m.Groups[1].Value);
        Assert.True(defined.Count >= 20, $"Expected >=20 defined BreezeIcons, found {defined.Count}");

        var missing = new List<string>();
        var useRx = new Regex(@"<BreezeIcon\b[^>]*?(?<!:)\bname=""([^""]+)""", RegexOptions.Compiled);
        foreach (var file in Directory.EnumerateFiles(uiDir, "*.vue", SearchOption.AllDirectories))
        {
            var lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                foreach (Match m in useRx.Matches(lines[i]))
                {
                    string iconName = m.Groups[1].Value;
                    if (!defined.Contains(iconName))
                        missing.Add($"{Path.GetFileName(file)}:{i + 1}: unknown BreezeIcon name=\"{iconName}\"");
                }
            }
        }

        Assert.True(missing.Count == 0,
            "Invalid BreezeIcon name(s) found (would render blank SVG!):\n" + string.Join("\n", missing));
    }

    [Fact]
    public void Guardrail_CsprojExcludesPhysicalContentFromSingleFileBundle()
    {
        string csprojPath = Path.Combine(FindRepoRoot(), "src", "UltimateControlCenter.csproj");
        string xml = File.ReadAllText(csprojPath);
        Assert.Contains("Include=\"wwwroot\\**\\*\"", xml);
        Assert.Contains("Include=\"Data\\**\\*\"", xml);
        int excludeCount = Regex.Matches(xml, @"<ExcludeFromSingleFile>true</ExcludeFromSingleFile>").Count;
        Assert.True(excludeCount >= 4,
            $"Expected <ExcludeFromSingleFile>true</ExcludeFromSingleFile> on all 4 physical Content groups (wwwroot, Data, Assets, scripts), found {excludeCount}.");
    }

    [Fact]
    public void Guardrail_PortableZipFilterNeverStripsDotNetLoggingOrRuntimeConfig()
    {
        string svcPath = Path.Combine(FindRepoRoot(), "src", "Services", "UserCustomizationAndRulesService.cs");
        string src = File.ReadAllText(svcPath);
        Assert.DoesNotContain(@"(\.bak|\.tmp|\.log|", src);
        Assert.Contains("UltimateControlCenter.runtimeconfig.json", src);
        Assert.Contains("allowedRootJson.Contains(leaf)", src);
    }

    [Fact]
    public void Guardrail_AiToolCatalogHasNoHardcodedOwnerHardwareNames()
    {
        string svcPath = Path.Combine(FindRepoRoot(), "src", "Services", "AiAssistantService.cs");
        string src = File.ReadAllText(svcPath);
        int start = src.IndexOf("ToolCatalog =", StringComparison.Ordinal);
        int end = src.IndexOf("AllowedTools =", start, StringComparison.Ordinal);
        Assert.True(start > 0 && end > start, "Could not locate ToolCatalog in AiAssistantService.cs");
        string catalogBlock = src[start..end];
        Assert.DoesNotContain("RX 6950 XT", catalogBlock, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("LG TV", catalogBlock, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Desk OLED", catalogBlock, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("run_live_bist_self_test", catalogBlock);
        Assert.Contains("run_symptom_troubleshooter", catalogBlock);
        Assert.Contains("inspect_game_preflight", catalogBlock);
    }

    [Fact]
    public void Guardrail_NoBase64EncodedPowerShellCommandAnywhereInSrc()
    {
        string srcDir = Path.Combine(FindRepoRoot(), "src");
        var violations = new List<string>();
        foreach (var file in Directory.EnumerateFiles(srcDir, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains(@"\obj\") || file.Contains(@"\bin\")) continue;
            var lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = StripLineComment(lines[i]);
                if (line.Contains("-EncodedCommand", StringComparison.OrdinalIgnoreCase))
                    violations.Add($"{Path.GetFileName(file)}:{i + 1}: {line.Trim()}");
            }
        }
        Assert.True(violations.Count == 0,
            "Base64 -EncodedCommand triggers Windows Defender / 3rd-party AV AMSI heuristics — use clean temp UTF-8 .ps1 -File via ProcessRunner instead:\n"
            + string.Join("\n", violations));
    }

    [Fact]
    public void Guardrail_CsprojHasPeMetadataAndAsInvokerManifest()
    {
        string repo = FindRepoRoot();
        string csproj = File.ReadAllText(Path.Combine(repo, "src", "UltimateControlCenter.csproj"));
        Assert.Contains("<ApplicationManifest>app.manifest</ApplicationManifest>", csproj);
        Assert.Contains("<Product>Ultimate Control Center</Product>", csproj);
        string manifestPath = Path.Combine(repo, "src", "app.manifest");
        Assert.True(File.Exists(manifestPath), "src/app.manifest missing");
        string manifest = File.ReadAllText(manifestPath);
        Assert.Contains("level=\"asInvoker\"", manifest);
    }

    [Fact]
    public void PreserveWindowsDownloadSecurityMetadata()
    {
        string src = Path.Combine(FindRepoRoot(), "src");
        Assert.DoesNotContain("UnblockBundledMotwStreams", File.ReadAllText(Path.Combine(src, "Program.cs")));
        Assert.DoesNotContain(":Zone.Identifier", File.ReadAllText(Path.Combine(src, "Services", "ProcessRunner.cs")));
    }

    [Fact]
    public void Guardrail_ProgramMainWindowTitleNeverHardcodesStaleVersion()
    {
        string prog = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "Program.cs"));
        Assert.DoesNotContain("Ultimate Control Center v10.7", prog);
        Assert.Contains("SentryTelemetryAndUpdaterService.GetCurrentAppVersion()", prog);
    }

    [Fact]
    public void Guardrail_AppVersionInfoMatchesCsprojAndCentralizesAllUserAgents()
    {
        string repo = FindRepoRoot();
        string csproj = File.ReadAllText(Path.Combine(repo, "src", "UltimateControlCenter.csproj"));
        var vm = Regex.Match(csproj, @"<Version>([^<]+)</Version>");
        Assert.True(vm.Success, "Could not find <Version> in UltimateControlCenter.csproj");
        string expectedVer = vm.Groups[1].Value.Trim();

        Assert.Equal(expectedVer, UltimateControlCenter.Services.AppVersionInfo.Version);
        Assert.Equal($"v{expectedVer}", UltimateControlCenter.Services.AppVersionInfo.DisplayVersion);
        Assert.Equal(expectedVer, UltimateControlCenter.Services.SentryTelemetryAndUpdaterService.GetCurrentAppVersion());
        Assert.Contains(expectedVer, UltimateControlCenter.Services.AppVersionInfo.UserAgent);
        Assert.Contains(expectedVer, UltimateControlCenter.Services.AppVersionInfo.BrowserUserAgent);
        Assert.Contains(expectedVer, UltimateControlCenter.Services.AppVersionInfo.RepoUserAgent);

        // Ensure NO service hardcodes stale UltimateControlCenter/<version> in User-Agent headers
        var staleUa = new List<string>();
        var rxHardcodedUa = new Regex(@"UltimateControlCenter/\d+\.\d+", RegexOptions.Compiled);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(repo, "src", "Services"), "*.cs"))
        {
            if (Path.GetFileName(file).Equals("AppVersionInfo.cs", StringComparison.OrdinalIgnoreCase)) continue;
            var lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = StripLineComment(lines[i]);
                if (rxHardcodedUa.IsMatch(line))
                    staleUa.Add($"{Path.GetFileName(file)}:{i + 1}: {line.Trim()}");
            }
        }
        Assert.True(staleUa.Count == 0,
            "Hardcoded UltimateControlCenter/<ver> User-Agent found — use AppVersionInfo instead:\n" + string.Join("\n", staleUa));

        // Ensure TopBar.vue, ThemeAndLayoutPopover.vue, and FriendsPartyView.vue never regress to hardcoded stale versions
        string topBar = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "components", "TopBar.vue"));
        Assert.DoesNotContain("v10.16.3", topBar);
        Assert.Contains("store.dash?.appVersion", topBar);
        string achSvc = File.ReadAllText(Path.Combine(repo, "src", "Services", "AchievementPopupOverlayService.cs"));
        Assert.DoesNotContain("Ultimate OS v7.38", achSvc);
    }

    [Fact]
    public void Guardrail_NoArchivedDs4WindowsOrDead404CoopModRepos()
    {
        string repo = FindRepoRoot();
        string compSvc = File.ReadAllText(Path.Combine(repo, "src", "Services", "CompanionSetupService.cs"));
        Assert.DoesNotContain("schmaldeo/DS4Windows", compSvc, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ds4windowsapp/DS4Windows", compSvc, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Pav-Osmolski/DS4Windows", compSvc, StringComparison.OrdinalIgnoreCase);

        string hdrSvc = File.ReadAllText(Path.Combine(repo, "src", "Services", "HdrGuardAndModUpdaterService.cs"));
        Assert.DoesNotContain("DeadCellsModding/DeadCellsLocalCoop", hdrSvc, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CelesteClassic/LocalCoop", hdrSvc, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Osman-Mujic/DeadCellsLocalCoop", hdrSvc, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("0x0ade/CelesteNet", hdrSvc, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(22631, null, 5, null, true, false)]     // Win11 23H2: OverlayTestMode=5 works
    [InlineData(22631, null, null, null, false, false)] // Win11 23H2: default MPO ON
    [InlineData(26100, null, 5, null, false, true)]     // Win11 24H2: OverlayTestMode=5 alone is legacy-only!
    [InlineData(26100, null, 5, 0, true, false)]        // Win11 24H2: OverlayTestMode=5 + OverlayMinFPS=0 works
    [InlineData(26300, null, 5, null, false, true)]     // Win11 26H2: OverlayTestMode=5 alone is ignored (legacy-only)!
    [InlineData(26300, 1, null, null, true, false)]     // Win11 26H2: GraphicsDrivers\DisableOverlays=1 works!
    public void MpoStatusEvaluator_HandlesWin10_23H2_24H2_And_25H2_26H2_Accurately(
        int osBuild, int? disableOverlays, int? overlayTestMode, int? overlayMinFps,
        bool expectedDisabled, bool expectedLegacyOnly)
    {
        var st = UltimateControlCenter.Services.PerformanceDriversService.EvaluateMpoStatus(
            osBuild, disableOverlays, overlayTestMode, overlayMinFps);
        Assert.Equal(expectedDisabled, st.Disabled);
        Assert.Equal(expectedLegacyOnly, st.LegacyOnly);
        if (osBuild >= 26200) Assert.Contains("DisableOverlays", st.AdminEnableCommand);
        else if (osBuild >= 26100) Assert.Contains("OverlayMinFPS", st.AdminEnableCommand);
        else Assert.Contains("OverlayTestMode", st.AdminEnableCommand);
    }

    /// <summary>
    /// Quote-aware line-comment stripper so URLs like "https://..." inside string literals
    /// never truncate the rest of the code line and hide a violation after the URL!
    /// </summary>
    internal static string StripLineComment(string line)
    {
        if (string.IsNullOrEmpty(line)) return string.Empty;
        bool inDouble = false;
        bool inSingle = false;
        for (int i = 0; i < line.Length - 1; i++)
        {
            char c = line[i];
            if (c == '\\' && (inDouble || inSingle))
            {
                i++; // skip escaped quote
                continue;
            }
            if (c == '"' && !inSingle) inDouble = !inDouble;
            else if (c == '\'' && !inDouble) inSingle = !inSingle;
            else if (!inDouble && !inSingle && c == '/' && line[i + 1] == '/')
            {
                return line[..i];
            }
        }
        return line;
    }

    internal static readonly Regex RxBrokenNumericFormat = new(@"\{[^{}\r\n]+:0\.[1-9]\}", RegexOptions.Compiled);
    internal static readonly Regex RxBrowserConfirm = new(@"\b(window\.)?confirm\s*\(", RegexOptions.Compiled);
    internal static readonly Regex RxHardcodedPathOrZCheck = new(@"(?i)(?<![A-Za-z0-9_\\\[\]-])([A-Z]:[\\/]|StartsWith\s*\(\s*@?""Z:)", RegexOptions.Compiled);
    internal static readonly Regex RxBareWaveOut = new(@"\bnew\s+WaveOutEvent\s*\(\s*\)(?!\s*\{\s*DeviceNumber\b)", RegexOptions.Compiled);

    // =========================================================================
    // INVARIA-UCC WAVE 1 PRE-SHIP INVARIANT GATE
    // =========================================================================

    [Fact]
    public void InvariaUcc_NoLiteralDigitNumericFormatSpecifiersAnywhereInSrc()
    {
        string srcDir = Path.Combine(FindRepoRoot(), "src");
        var violations = new List<string>();
        var rx = RxBrokenNumericFormat;

        foreach (var file in Directory.EnumerateFiles(srcDir, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains(@"\obj\") || file.Contains(@"\bin\")) continue;
            var lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = StripLineComment(lines[i]);
                if (rx.IsMatch(line))
                    violations.Add($"{Path.GetFileName(file)}:{i + 1}: {line.Trim()}");
            }
        }

        Assert.True(violations.Count == 0,
            "Invaria-UCC Gate: Broken C# numeric format `:0.1`/`:0.2` detected (use `:0.0` / `:0.00` instead!):\n" +
            string.Join("\n", violations));
    }

    [Fact]
    public void InvariaUcc_SyncIgpuOffloadNeverPinsObs64ToIgpu()
    {
        string scriptPath = Path.Combine(FindRepoRoot(), "scripts", "Sync-iGpuOffload.ps1");
        Assert.True(File.Exists(scriptPath), "scripts/Sync-iGpuOffload.ps1 missing");
        string ps1 = File.ReadAllText(scriptPath);
        int candStart = ps1.IndexOf("$staticCandidates", StringComparison.Ordinal);
        int candEnd = ps1.IndexOf(")", candStart, StringComparison.Ordinal);
        Assert.True(candStart >= 0 && candEnd > candStart);
        // Wait: Join-Path uses parentheses inside $staticCandidates, so check up to `$neverPinToIgpu`
        int neverIdx = ps1.IndexOf("$neverPinToIgpu", StringComparison.Ordinal);
        Assert.True(neverIdx > candStart, "Expected $neverPinToIgpu block in Sync-iGpuOffload.ps1");
        string candidatesBlock = string.Join("\n", ps1[candStart..neverIdx]
            .Split('\n')
            .Where(l => !l.TrimStart().StartsWith("#", StringComparison.Ordinal)));
        Assert.DoesNotContain("obs64.exe", candidatesBlock, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void InvariaUcc_GamepadEngineSleepsWhenZeroPadsAndClosesAllStoreModals()
    {
        string repo = FindRepoRoot();
        string gpJs = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "composables", "useGamepad.js"));
        Assert.Contains("gamepadconnected", gpJs);
        Assert.Contains("pads.length === 0", gpJs);

        string[] requiredModalChecks =
        {
            "store.tvMode", "store.omniboxOpen", "store.layoutPopoverOpen",
            "store.eventDrawerOpen", "store.downloadsDrawerOpen", "store.consoleOpen",
            "store.firstRunWizardOpen", "store.autoTuneModal", "store.askGameModal",
            "store.collectionModal", "store.playniteModal", "store.hydraModal",
            "store.dlcModal", "store.updatesModal", "store.steamParityModal",
            "store.gameStudioId", "store.filmDossierId", "store.openTvSeriesId",
            "store.infoModal", "jukebox.queueModalOpen",
            "confirmState", "sharedCardMenu"
        };
        foreach (var modalKey in requiredModalChecks)
        {
            Assert.Contains(modalKey, gpJs);
        }
    }

    [Fact]
    public void InvariaUcc_ZeroBrowserWindowConfirmCallsInVueUi()
    {
        string uiDir = Path.Combine(FindRepoRoot(), "ui-src", "src");
        var violations = new List<string>();
        var rx = RxBrowserConfirm;

        foreach (var file in Directory.EnumerateFiles(uiDir, "*.*", SearchOption.AllDirectories))
        {
            string ext = Path.GetExtension(file);
            if (!ext.Equals(".vue", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".js", StringComparison.OrdinalIgnoreCase))
                continue;

            var lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string trimmed = lines[i].Trim();
                if (trimmed.StartsWith("//", StringComparison.Ordinal) ||
                    trimmed.StartsWith("*", StringComparison.Ordinal) ||
                    trimmed.StartsWith("/*", StringComparison.Ordinal))
                    continue;
                string line = StripLineComment(lines[i]);
                if (rx.IsMatch(line))
                    violations.Add($"{Path.GetFileName(file)}:{i + 1}: {trimmed}");
            }
        }

        Assert.True(violations.Count == 0,
            "Invaria-UCC Gate: Raw browser confirm()/window.confirm() detected in Vue UI — use `await askConfirm(...)` instead:\n" +
            string.Join("\n", violations));
    }

    [Fact]
    public void InvariaUcc_ZeroHardcodedDrivePathsOrLegacyZDriveChecksAcrossCSharpScriptsAndVue()
    {
        string repo = FindRepoRoot();
        var violations = new List<string>();

        string[] allowedProseMarkers =
        {
            "argPlaceholder =",
            "placeholder=",
            "hint:",
            "(e.g. D:\\\\films",
            "C:\\Users\\<REDACTED>",
            "Kernel crash dump recorded in C:\\\\Windows\\\\Minidump",
            "C:\\Windows\\Minidump",
            "C:\\AMD",
            "such as C:\\Games\\UltimateControlCenter"
        };

        // 1. Audit all C# source files under src/ across ALL 26 drive letters (A:-Z:) and both \ and /
        foreach (var file in Directory.EnumerateFiles(Path.Combine(repo, "src"), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains(@"\obj\") || file.Contains(@"\bin\")) continue;
            string cleaned = Regex.Replace(File.ReadAllText(file), @"/\*[\s\S]*?\*/", m => new string('\n', m.Value.Count(c => c == '\n')));
            var lines = cleaned.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string rawLine = lines[i].TrimEnd('\r');
                string trimmed = rawLine.Trim();
                if (trimmed.StartsWith("//", StringComparison.Ordinal)) continue;
                string codeOnly = StripLineComment(rawLine);
                if (allowedProseMarkers.Any(m => codeOnly.Contains(m, StringComparison.Ordinal))) continue;

                if (RxHardcodedPathOrZCheck.IsMatch(codeOnly))
                    violations.Add($"src/{Path.GetRelativePath(Path.Combine(repo, "src"), file)}:{i + 1}: {trimmed}");
            }
        }

        // 2. Audit all bundled PowerShell & batch scripts under scripts/
        foreach (var file in Directory.EnumerateFiles(Path.Combine(repo, "scripts"), "*.*", SearchOption.AllDirectories))
        {
            string ext = Path.GetExtension(file);
            if (!ext.Equals(".ps1", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".cmd", StringComparison.OrdinalIgnoreCase))
                continue;

            string text = File.ReadAllText(file);
            if (ext.Equals(".ps1", StringComparison.OrdinalIgnoreCase))
                text = Regex.Replace(text, @"<#[\s\S]*?#>", m => new string('\n', m.Value.Count(c => c == '\n')));

            var lines = text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string trimmed = lines[i].Trim();
                if (trimmed.StartsWith("#", StringComparison.Ordinal) ||
                    trimmed.StartsWith("REM ", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith("::", StringComparison.Ordinal))
                    continue;

                int hashComment = lines[i].IndexOf('#');
                string codeOnly = (ext.Equals(".ps1", StringComparison.OrdinalIgnoreCase) && hashComment >= 0)
                    ? lines[i][..hashComment]
                    : lines[i];

                if (RxHardcodedPathOrZCheck.IsMatch(codeOnly))
                    violations.Add($"scripts/{Path.GetRelativePath(Path.Combine(repo, "scripts"), file)}:{i + 1}: {trimmed}");
            }
        }

        // 3. Audit all Vue & JS files under ui-src/src/
        string uiDir = Path.Combine(repo, "ui-src", "src");
        foreach (var file in Directory.EnumerateFiles(uiDir, "*.*", SearchOption.AllDirectories))
        {
            string ext = Path.GetExtension(file);
            if (!ext.Equals(".vue", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".js", StringComparison.OrdinalIgnoreCase))
                continue;

            string cleaned = Regex.Replace(File.ReadAllText(file), @"<!--[\s\S]*?-->|/\*[\s\S]*?\*/", m => new string('\n', m.Value.Count(c => c == '\n')));
            var lines = cleaned.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string rawLine = lines[i].TrimEnd('\r');
                string trimmed = rawLine.Trim();
                if (trimmed.StartsWith("//", StringComparison.Ordinal)) continue;
                string codeOnly = StripLineComment(rawLine);
                if (allowedProseMarkers.Any(m => codeOnly.Contains(m, StringComparison.Ordinal))) continue;

                if (RxHardcodedPathOrZCheck.IsMatch(codeOnly))
                    violations.Add($"ui-src/src/{Path.GetRelativePath(uiDir, file)}:{i + 1}: {trimmed}");
            }
        }

        Assert.True(violations.Count == 0,
            "Invaria-UCC Wave 7 Gate: Hardcoded drive path or legacy StartsWith(\"Z:\") detected — use PcProfile / UniversalPlatformResolver instead!\n" +
            string.Join("\n", violations));
    }

    // =========================================================================
    // NEGATIVE / MUTATION SELF-TESTS (PROVES INVARIA-UCC CATCHES PLANTED BUGS!)
    // =========================================================================

    [Theory]
    [InlineData(@"string p = @""D:\Games\EldenRing"";", true)]
    [InlineData(@"string p = ""F:/Movies/Alien.mkv"";", true)]
    [InlineData(@"if (dir.StartsWith(""Z:"", StringComparison.OrdinalIgnoreCase))", true)]
    [InlineData(@"Fetch(""https://api.example.com/v1"", @""D:\GameTools\secret""); // comment", true)]
    [InlineData(@"string url = ""https://ucc.zuhal.dev/api/health""; // e.g. D:\Games in comment is fine", false)]
    [InlineData(@"string rx = @""^\|?[\s:\-|]+\|?$"";", false)]
    [InlineData(@"string tok = ""{GameToolsDir}\\SystemState"";", false)]
    public void InvariaUcc_SelfTest_ZeroPathDetector_CatchesPlantedPathsEvenAfterUrls_AndIgnoresComments(string sampleLine, bool shouldFlag)
    {
        string codeOnly = StripLineComment(sampleLine);
        Assert.Equal(shouldFlag, RxHardcodedPathOrZCheck.IsMatch(codeOnly));
    }

    [Theory]
    [InlineData(@"if (confirm('Delete file?')) { run(); }", true)]
    [InlineData(@"const u = 'https://ucc.zuhal.dev'; if (window.confirm('Sure?')) {}", true)]
    [InlineData(@"// window.confirm('inside comment should not trigger')", false)]
    [InlineData(@"if (await askConfirm('Delete file?')) { run(); }", false)]
    public void InvariaUcc_SelfTest_BrowserConfirmDetector_CatchesConfirmEvenAfterUrls(string sampleLine, bool shouldFlag)
    {
        string codeOnly = StripLineComment(sampleLine);
        Assert.Equal(shouldFlag, RxBrowserConfirm.IsMatch(codeOnly));
    }

    [Theory]
    [InlineData(@"string s = $""{tempC:0.1} °C"";", true)]
    [InlineData(@"string s = $""https://x.dev {mb:0.2} MB"";", true)]
    [InlineData(@"string s = $""{tempC:0.0} °C / {mb:0.00} MB""; // :0.1 in comment", false)]
    [InlineData(@"new WaveOutEvent()", false)]
    public void InvariaUcc_SelfTest_BrokenNumericFormatAndWaveOutDetectors_WorkAccurately(string sampleLine, bool shouldFlagFormat)
    {
        string codeOnly = StripLineComment(sampleLine);
        Assert.Equal(shouldFlagFormat, RxBrokenNumericFormat.IsMatch(codeOnly));
        if (sampleLine == "new WaveOutEvent()")
            Assert.Matches(RxBareWaveOut, codeOnly);
        Assert.DoesNotMatch(RxBareWaveOut, "new WaveOutEvent { DeviceNumber = 0 }");
    }

    [Fact]
    public void InvariaUcc_SidebarFooterShowsOnlyConfigurableShortcuts_AndWindowSupports8EdgeResizing()
    {
        string repo = FindRepoRoot();
        string sidebar = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "components", "SidebarNav.vue"));
        Assert.DoesNotContain("Dual-Axis 11-Color System", sidebar);
        Assert.Contains("/api/watchers/shortcuts", sidebar);
        Assert.Contains("beginRebindOrCycle", sidebar);

        string prog = File.ReadAllText(Path.Combine(repo, "src", "Program.cs"));
        Assert.Contains("WS_THICKFRAME", prog);
        Assert.Contains("WM_NCCALCSIZE", prog);
        Assert.Contains("RESIZE_WINDOW:", prog);

        string appVue = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "App.vue"));
        foreach (var edge in new[] { "LEFT", "RIGHT", "TOP", "BOTTOM", "TOPLEFT", "TOPRIGHT", "BOTTOMLEFT", "BOTTOMRIGHT" })
            Assert.Contains($"startWindowResize('{edge}')", appVue);
    }

    [Fact]
    public void Guardrail_AllFrontendApiCallsMatchRegisteredBackendEndpoints()
    {
        string repo = FindRepoRoot();
        string srcDir = Path.Combine(repo, "src");
        string uiSrcDir = Path.Combine(repo, "ui-src", "src");

        var backendRoutes = new List<string>();
        var routeRegexes = new List<Regex>();
        var rxMap = new Regex(@"\bMap(?:Get|Post|Put|Delete|Patch|Methods)\s*\(\s*""(/api/[^""]+)""", RegexOptions.Compiled);

        foreach (var csFile in Directory.EnumerateFiles(srcDir, "*.cs", SearchOption.AllDirectories))
        {
            if (csFile.Contains(@"\bin\") || csFile.Contains(@"\obj\")) continue;
            string csText = File.ReadAllText(csFile);
            foreach (Match m in rxMap.Matches(csText))
            {
                string route = m.Groups[1].Value;
                backendRoutes.Add(route);
                string pattern = "^" + Regex.Replace(route, @"\{[^}]+\}", @"[^/?#]+") + "$";
                routeRegexes.Add(new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.Compiled));
            }
        }

        Assert.True(routeRegexes.Count >= 800, $"Expected 800+ backend /api/ routes, discovered {routeRegexes.Count}");

        var rxFrontendCall = new Regex(@"\b(?:api|fetch|EventSource)\s*\(\s*[`'""](/api/[^`'""\s?]+)", RegexOptions.Compiled);
        var violations = new List<string>();

        foreach (var uiFile in Directory.EnumerateFiles(uiSrcDir, "*.*", SearchOption.AllDirectories))
        {
            if (!uiFile.EndsWith(".vue", StringComparison.OrdinalIgnoreCase) &&
                !uiFile.EndsWith(".js", StringComparison.OrdinalIgnoreCase))
                continue;

            var lines = File.ReadAllLines(uiFile);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = StripLineComment(lines[i]);
                foreach (Match m in rxFrontendCall.Matches(line))
                {
                    string rawPath = m.Groups[1].Value;
                    int idxExpr = rawPath.IndexOf("${", StringComparison.Ordinal);
                    string normalized = rawPath;
                    string? dynamicSubRoutePrefix = null;
                    if (idxExpr >= 0 && !rawPath.Contains("}/", StringComparison.Ordinal))
                    {
                        string prefix = rawPath[..idxExpr];
                        if (prefix.EndsWith("/", StringComparison.Ordinal))
                        {
                            dynamicSubRoutePrefix = prefix;
                            normalized = prefix + "DUMMY_SEG";
                        }
                        else
                        {
                            normalized = prefix;
                        }
                    }
                    normalized = Regex.Replace(normalized, @"\$\{[^}]+\}", "DUMMY_SEG");
                    if (normalized.Length > 5 && normalized.EndsWith("/", StringComparison.Ordinal))
                        normalized += "DUMMY_SEG";

                    bool matched = routeRegexes.Any(rx => rx.IsMatch(normalized))
                        || (dynamicSubRoutePrefix != null && backendRoutes.Any(r =>
                            r.StartsWith(dynamicSubRoutePrefix, StringComparison.OrdinalIgnoreCase) &&
                            r.Length > dynamicSubRoutePrefix.Length &&
                            !r[dynamicSubRoutePrefix.Length..].Contains('/')));
                    if (!matched)
                        violations.Add($"{Path.GetRelativePath(repo, uiFile)}:{i + 1} -> {rawPath}");
                }
            }
        }

        Assert.True(violations.Count == 0,
            "Frontend Vue/JS calls unregistered local /api/ route(s) (guaranteed 404 at runtime!):\n" +
            string.Join("\n", violations));
    }
}
