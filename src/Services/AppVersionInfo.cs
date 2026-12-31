using System.Reflection;

namespace UltimateControlCenter.Services;

/// <summary>
/// Single source of truth for Ultimate Control Center's assembly version and HTTP User-Agent strings.
/// Keeps UI version displays, portable ZIP filenames, READ-ME-FIRST.txt, fallback headers, and all
/// outbound HTTP User-Agents automatically synchronized with UltimateControlCenter.csproj.
/// </summary>
public static class AppVersionInfo
{
    public static string Version { get; } = ResolveVersion();
    public static string DisplayVersion => $"v{Version}";
    public static string UserAgent => $"UltimateControlCenter/{Version}";
    public static string HttpUserAgent => UserAgent;
    public static string BrowserUserAgent => $"Mozilla/5.0 (Windows NT 10.0; Win64; x64) UltimateControlCenter/{Version}";
    public static string RepoUserAgent => $"UltimateControlCenter/{Version} (+https://github.com/nubabanu/UltimateControlCenter-Public)";

    private static string ResolveVersion()
    {
        try
        {
            var asm = typeof(AppVersionInfo).Assembly;
            var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(info))
            {
                int plus = info.IndexOf('+');
                string clean = (plus > 0 ? info[..plus] : info).Trim().TrimStart('v', 'V');
                if (!string.IsNullOrWhiteSpace(clean)) return clean;
            }
            var v = asm.GetName().Version;
            if (v != null && (v.Major > 0 || v.Minor > 0))
                return $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
        }
        catch { }
        return "10.48.0";
    }
}
