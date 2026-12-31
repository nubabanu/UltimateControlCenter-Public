using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace UltimateControlCenter.Services;

internal static class AppUpdatePackage
{
    internal static bool MatchesVersion(string expected, string actual)
    {
        static Version? Parse(string input) => Version.TryParse(input.TrimStart('v','V'), out var v)
            ? new Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision)) : null;
        return Parse(expected) is { } value && value.Equals(Parse(actual));
    }

    internal static void Validate(string dir, string? version)
    {
        var web = Path.Combine(dir, "wwwroot");
        var dll = FileVersionInfo.GetVersionInfo(Path.Combine(dir, "UltimateControlCenter.dll"));
        var exe = FileVersionInfo.GetVersionInfo(Path.Combine(dir, "UltimateControlCenter.exe"));
        string actual = $"{dll.FileMajorPart}.{dll.FileMinorPart}.{dll.FileBuildPart}";
        if (dll.ProductName != "Ultimate Control Center" || exe.ProductName != dll.ProductName ||
            exe.FileVersion != dll.FileVersion || (version != null && !MatchesVersion(version, actual)) ||
            File.ReadAllText(Path.Combine(web, "ucc-edition.txt")).Trim() != "Standard" ||
            !File.Exists(Path.Combine(dir, "scripts", "Apply-UccSelfUpdate.ps1")))
            throw new InvalidDataException("Expected a complete matching Standard release.");
        string index = File.ReadAllText(Path.Combine(web, "index.html"));
        var assets = Regex.Matches(index, @"(?:src|href)=[""'](?:\.?/)?(assets/[^""'?]+)");
        if (!assets.Any(m => m.Groups[1].Value.EndsWith(".js")) ||
            assets.Any(m => !File.Exists(ReviewedFiles.Below(web, m.Groups[1].Value))))
            throw new InvalidDataException("Release UI assets are missing.");
    }

    internal static string[] RestartArguments(string[] args, string root, int port)
    {
        var result = new List<string> { "--gametools-dir", Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), "--port", port.ToString() };
        for (int i = 0; i < args.Length; i++)
        {
            if ((args[i] is "--workspace-dir" or "--profile") && i + 1 < args.Length)
            {
                string key = args[i++];
                result.Add(key);
                result.Add(key == "--workspace-dir" ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[i])) : Path.GetFullPath(args[i]));
            }
            else if (args[i] is "--start-minimized" or "--minimized" or "--no-boot-side-effects" or "--isolated-test" or "--isolated-portable" or "--headless-server" or "--enable-host-features")
                result.Add(args[i]);
        }
        return result.ToArray();
    }

    internal static JsonElement? LastReport(string folder)
    {
        try { return JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(folder, "last-app-update.json"))); }
        catch { return null; }
    }

    internal static ProcessStartInfo Installer(string script, string staged, string live, string rollback)
    {
        int port = Program.ActiveLoopbackPort;
        var args = RestartArguments(Environment.GetCommandLineArgs(), ProcessRunner.GameToolsDir, port);
        string report = Path.Combine(Path.GetDirectoryName(rollback)!, "last-app-update.json");
        return new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(live)!,
            ArgumentList = { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "-ParentPid", Environment.ProcessId.ToString(),
                "-StagedAppDir", staged, "-LiveAppDir", live, "-RollbackDir", rollback,
                "-WatchdogSeconds", "25", "-HealthUrl", $"http://127.0.0.1:{port}/healthz",
                "-ReportPath", report, "-RelaunchArgsBase64", Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(args)) }
        };
    }
}
