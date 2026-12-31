using System.Diagnostics;

namespace UltimateControlCenter.Services;

internal readonly record struct GameImage(string Path,int Pid,DateTime StartedUtc);

/// <summary>One full path and process generation. A launcher window or folder match is not a game.</summary>
internal static class GameStart
{
    private static readonly Lock Gate=new();
    private static readonly HashSet<string> Starting=new(StringComparer.OrdinalIgnoreCase);
    internal sealed class Reservation(string target) : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            lock(Gate)
            {
                if(!_disposed)Starting.Remove(target);
                _disposed=true;
            }
        }
    }

    internal static Reservation? Reserve(string target)
    {
        if(string.IsNullOrWhiteSpace(target))return null;
        lock(Gate)return Starting.Add(target)?new(target):null;
    }

    internal static string Target(string? supplied)
    {
        if(string.IsNullOrWhiteSpace(supplied))return "";
        try
        {
            string path=supplied.Trim();
            if(path.Length>=2 && path[0]=='"' && path[^1]=='"')path=path[1..^1];
            if(path.IndexOfAny(['"','*','?','<','>','|'])>=0 || path.Length<4 || path[2..].Contains(':') ||
                path.Any(char.IsControl) || path.StartsWith(@"\\",StringComparison.Ordinal))return "";
            if(!Path.IsPathFullyQualified(path) || !path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))return "";
            path=Path.GetFullPath(path);
            foreach(string part in path[3..].Split('\\',StringSplitOptions.RemoveEmptyEntries))
            {
                string name=part.Split('.')[0].TrimEnd().ToUpperInvariant();
                if (part.EndsWith(' ') || part.EndsWith('.') || name is "CON" or "NUL" or "PRN" or "AUX" or "CLOCK$" or "CONIN$" or "CONOUT$" ||
                    name.Length==4 && (name.StartsWith("COM",StringComparison.Ordinal) || name.StartsWith("LPT",StringComparison.Ordinal)) &&
                    "0123456789¹²³".Contains(name[3])) return "";
            }
            string stem=Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
            if(stem is "" or "steam" or "steamwebhelper" or "epicgameslauncher" or "galaxyclient" or "explorer" or
                "playnite.fullscreenapp" or "playnite.desktopapp" or "ubisoftconnect" or "upc" or "eadesktop"
                or "battle.net" or "heroic" or "msiexec" or "cmd" or "powershell" or "pwsh" or "rundll32"
                or "unitycrashhandler64" or "unitycrashhandler32" or "crashreportclient" or "setup" or "uninstall")
                return "";
            return path;
        }
        catch {return "";}
    }

    internal static bool Matches(string target,GameImage found,DateTime requestedUtc,int pid=0,DateTime confirmed=default) =>
        target.Length!=0 && found.Pid>0 && (pid==0 || found.Pid==pid) && found.StartedUtc!=default &&
        found.StartedUtc>=requestedUtc && (confirmed==default || found.StartedUtc==confirmed) &&
        target.Equals(found.Path,StringComparison.OrdinalIgnoreCase);

    internal static GameImage? Read(int pid)
    {
        try
        {
            using var proc=Process.GetProcessById(pid);
            var started=proc.StartTime.ToUniversalTime();
            string path=Target(PlayniteParityService.TryQueryProcessImagePathFast(pid));
            if(path.Length==0 || proc.HasExited)return null;
            return new(path,pid,started);
        }
        catch {return null;}
    }

    internal static GameImage? Find(string target,DateTime requestedUtc,int pid=0,DateTime confirmed=default,ProcessTableSnapshot? snapshot=null)
    {
        if(target.Length==0)return null;
        if(pid>0)
            return Read(pid) is { } known && Matches(target,known,requestedUtc,pid,confirmed) ? known : null;
        var current=snapshot ?? ActiveProcessSnapshotService.Shared.GetSnapshot(0);
        if(!current.PidsByStem.TryGetValue(Path.GetFileNameWithoutExtension(target),out var candidates))return null;
        foreach(int candidate in candidates)
            if(Read(candidate) is { } image && Matches(target,image,requestedUtc))return image;
        return null;
    }

    internal static bool ValidId(string? id) => !string.IsNullOrWhiteSpace(id) && id.Length<=256
        && id.All(c=>char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' or ':' or '@') && !id.Contains("..",StringComparison.Ordinal);
    internal static bool ValidApp(string value) =>
        value.Length<=512 && value.Count(c=>c=='!')==1 && value.Split('!').All(ValidId);

    internal static bool CurrentFrame(FrameReading reading,int currentPid,long last,long now) =>
        currentPid>0 && reading.Pid==currentPid && reading.At>last && now>=reading.At && now-reading.At<3000 &&
        double.IsFinite(reading.Fps) && reading.Fps>1;
}
