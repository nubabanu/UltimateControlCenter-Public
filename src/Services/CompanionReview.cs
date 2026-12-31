using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace UltimateControlCenter.Services;

internal static class CompanionReview
{
    internal sealed record Offer(string Id, string Installed, string Offered, string Name, string Source);
    internal sealed record Report(string Status, DateTime CheckedAtUtc, List<Offer> Rows, string Message);
    internal sealed record Approval(string Id, string Installed, string Offered, string? PackageId = null,
        string? ExePath = null, string? ObservedExeVersion = null);

    internal static bool SameExecutable(Approval approved, string? path, string version) =>
        string.Equals(approved.ExePath ?? "", path ?? "", StringComparison.OrdinalIgnoreCase)
        && string.Equals(approved.ObservedExeVersion ?? "", version, StringComparison.OrdinalIgnoreCase);

    internal static bool ReachedOffer(Approval approved, string? path, string version)
    {
        if (string.IsNullOrEmpty(path) || !path.Equals(approved.ExePath, StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(version)) return false;
        static string Normal(string input)
        {
            string v = input.Trim().TrimStart('v','V');
            if (v.Split('.').All(n => n.Length > 0 && n.All(char.IsAsciiDigit)))
                while (v.EndsWith(".0", StringComparison.Ordinal)) v = v[..^2];
            return v;
        }
        return Normal(approved.Offered).Equals(Normal(version), StringComparison.OrdinalIgnoreCase)
            && !Normal(approved.ObservedExeVersion ?? "").Equals(Normal(version), StringComparison.OrdinalIgnoreCase);
    }

    internal static string Clean(string raw) =>
        Regex.Replace(raw, @"\x1b\[[\d;?]*[ -/]*[@-~]", "").Replace("\r", "\n");

    internal static Report Scan(bool available, bool timeout, int exitCode, string stdout, string stderr, DateTime checkedAtUtc)
    {
        Report Error(string kind, string note) => new(kind, checkedAtUtc, [], note);
        if (!available) return Error("missing", "WinGet is unavailable.");
        if (timeout) return Error("timed-out", "WinGet did not finish in time.");
        if (exitCode != 0 || !string.IsNullOrWhiteSpace(stderr))
            return Error("failed", $"WinGet returned an error ({exitCode}).");
        string clean = Clean(stdout);
        bool table = false;
        int? advertised = null;
        var rows = new Dictionary<string, Offer>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in clean.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Regex.IsMatch(line, @"^-{5,}$")) { table = true; continue; }
            if (!table) continue;
            var count = Regex.Match(line, @"(?i)^(\d+)\s+(?:upgrades?|updates?|Aktualisierungen?|yükseltme)\b");
            if (count.Success && int.TryParse(count.Groups[1].Value, out int total)) { advertised = total; continue; }
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 4) continue;
            bool explicitSource = parts[^1].Equals("winget", StringComparison.OrdinalIgnoreCase) || parts[^1].Equals("msstore", StringComparison.OrdinalIgnoreCase);
            int last = parts.Length - (explicitSource ? 2 : 1);
            if (last < 3) continue;
            string source = explicitSource ? parts[^1].ToLowerInvariant() : "winget";
            string offered = parts[last], installed = parts[last - 1];
            int pos = last - 2;
            if (installed.EndsWith(')'))
            {
                int start = Array.FindLastIndex(parts, last - 1, last - 2, t => t.StartsWith('('));
                if (start < 3) continue;
                pos = start - 2;
                installed = string.Join(" ", parts[(start - 1)..last]);
            }
            if (pos > 1 && parts[pos] is "<" or ">") installed = parts[pos--] + " " + installed;
            string id = parts[pos];
            if (!Regex.IsMatch(id, @"^(?:[A-Za-z0-9_+-]+\.[A-Za-z0-9._+-]+|[A-Z0-9]{10,18})$") ||
                !Regex.IsMatch(offered, @"^v?\d[0-9A-Za-z.+_~-]*$") ||
                !Regex.IsMatch(installed, @"^(?:[<>]\s*)?v?\d[0-9A-Za-z.+_~-]*(?: \([^()\r\n]+\))?$") ||
                installed == offered || id.EndsWith('.')) continue;
            var item = new Offer(id, installed, offered, string.Join(" ", parts[..pos]), source);
            if (rows.TryGetValue(id, out var previous) && previous != item)
                return Error("unreadable", "WinGet returned conflicting versions for a package.");
            rows[id] = item;
        }
        bool empty = Regex.IsMatch(clean, @"(?im)^\s*(No installed package found matching input criteria\.|No applicable upgrade found\.|Es wurde kein installiertes Paket gefunden, das den Eingabekriterien entspricht\.|Es wurde kein zutreffendes Upgrade gefunden\.)\s*$");
        if ((rows.Count == 0 && !empty && advertised != 0) || (advertised.HasValue && advertised != rows.Count))
            return Error("unreadable", "WinGet returned incomplete or unfamiliar results. Review the source and rescan.");
        return new("ok", checkedAtUtc, rows.Values.ToList(),
            "WinGet offers only. Portable tools, other sources and versions WinGet could not determine need separate checks.");
    }

    internal static string Decision(string approvedId, string approvedInstalled, string approvedOffered,
        string currentId, string currentInstalled, string currentOffered, bool running)
    {
        if (string.IsNullOrWhiteSpace(approvedId) || string.IsNullOrWhiteSpace(approvedInstalled) ||
            string.IsNullOrWhiteSpace(approvedOffered) || approvedInstalled == approvedOffered ||
            !approvedId.Equals(currentId, StringComparison.OrdinalIgnoreCase) ||
            approvedInstalled != currentInstalled || approvedOffered != currentOffered) return "changed";
        return running ? "running" : "ready";
    }

    internal static List<Approval> Approvals(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("approved", out var rows) ||
            rows.ValueKind != JsonValueKind.Array) return [];
        try
        {
            var result = rows.Deserialize<List<Approval>>(JsonSerializerOptions.Web);
            if (result == null || result.Any(x => x == null || string.IsNullOrWhiteSpace(x.Id) ||
                string.IsNullOrWhiteSpace(x.Installed) || string.IsNullOrWhiteSpace(x.Offered)) ||
                result.Select(x => x.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != result.Count) return [];
            return result;
        }
        catch (JsonException) { return []; }
    }
}

public sealed partial class CompanionSetupService
{
    private readonly Lock _providerLock = new();
    private CompanionReview.Report? _lastPackages;

    private static (bool Timeout, int Code, string Output, string Error) ReadPackages(string winget, params string[] args)
    {
        try
        {
            var start = new ProcessStartInfo(winget)
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
                CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            foreach (var a in args) start.ArgumentList.Add(a);
            using var p = Process.Start(start);
            if (p == null) return (false, -1, "", "No process.");
            var output = p.StandardOutput.ReadToEndAsync();
            var error = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(25000) || !Task.WaitAll([output, error], 2500))
            {
                try { p.Kill(); } catch { }
                return (true, -1, "", "");
            }
            return (false, p.ExitCode, output.GetAwaiter().GetResult(), error.GetAwaiter().GetResult());
        }
        catch { return (false, -1, "", "WinGet failed."); }
    }

    private CompanionReview.Report ReadOffers(bool refresh)
    {
        if (PcProfileManager.PortableIsolatedMode || PcProfileManager.LocalOnly)
            return new("isolated", DateTime.UtcNow, [], "External package checks are disabled in this session.");
        lock (_providerLock)
        {
            if (!refresh && _lastPackages is { } known && (DateTime.UtcNow - known.CheckedAtUtc).TotalSeconds < 60) return known;
            string? path = FindWingetExe();
            if (path == null) return _lastPackages = CompanionReview.Scan(false, false, 0, "", "", DateTime.UtcNow);
            var (timedOut, code, stdout, stderr) = ReadPackages(path, "list", "--upgrade-available", "--source", "winget", "--disable-interactivity");
            return _lastPackages = CompanionReview.Scan(true, timedOut, code, stdout, stderr, DateTime.UtcNow);
        }
    }

    internal static bool VerifyPackageVersion(string output, string packageId, string version)
    {
        if (string.IsNullOrWhiteSpace(packageId) || string.IsNullOrWhiteSpace(version)) return false;
        var pattern = @"(?im)^\s*[^\r\n]+[ \t]+" + Regex.Escape(packageId) + @"[ \t]+" + Regex.Escape(version) + @"(?:[ \t]|$)";
        return Regex.IsMatch(CompanionReview.Clean(output), pattern);
    }

    private static string SelectedFileVersion(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return "";
        try
        {
            // Registry display versions may belong to a different copy.
            var info = FileVersionInfo.GetVersionInfo(path);
            string version = (info.FileVersion ?? "").Trim();
            return version is "0" or "0.0" or "0.0.0" or "0.0.0.0" ? "" : version;
        }
        catch { return ""; }
    }

    private async Task<(int Exit, bool Verified, string Message, bool PackageVerified, bool? ExecutableVerified)> ApplyVerifiedPackageAsync(string wg,
        CompanionReview.Approval review, string packageId, string name, bool includeRunning, Def? tool)
    {
        try
        {
            var current = ReadOffers(true);
            var row = current.Rows.FirstOrDefault(x => x.Id.Equals(packageId, StringComparison.OrdinalIgnoreCase) && x.Source == "winget");
            if (current.Status != "ok" || row == null) return (-1, false, "No current matching offer. Rescan before updating.", false, null);
            string? path = tool?.LocateExe();
            if (!CompanionReview.SameExecutable(review, path, SelectedFileVersion(path)))
                return (-1, false, "Selected executable changed. Review the current path and version.", false, null);
            var running = CaptureRunningProcessNamesFast();
            bool open = DetectIfWingetTargetRunning(packageId, name, running).IsRunning ||
                (!string.IsNullOrEmpty(path) && running.Contains(Path.GetFileNameWithoutExtension(path)));
            string decision = CompanionReview.Decision(review.PackageId ?? review.Id, review.Installed, review.Offered,
                row.Id, row.Installed, row.Offered, open && (!includeRunning || tool != null));
            if (decision != "ready") return (-1, false, $"Skipped · {decision}. Check the app and rescan.", false, null);
            var (exit, detail) = await RunWingetOneSystemPkgAsync(wg, packageId, row.Offered);
            if (exit != 0) return (exit, false, $"WinGet code {exit}. {detail}", false, null);
            var result = ReadPackages(wg, "list", "--exact", "--id", packageId, "--source", "winget", "--disable-interactivity");
            if (result.Timeout || result.Code != 0 || !string.IsNullOrWhiteSpace(result.Error) ||
                !VerifyPackageVersion(result.Output, packageId, row.Offered))
                return (exit, false, "Installer exited. Installed package version not verified. Rescan.", false, null);
            string note = $"WinGet reports {name} {row.Offered}.";
            if (tool == null) return (exit, true, note, true, null);
            string? selected = tool.LocateExe();
            string version = SelectedFileVersion(selected);
            bool updated = CompanionReview.ReachedOffer(review, selected, version);
            string detailVersion = version.Length == 0 ? "version unavailable" : version;
            note += updated ? $" UCC executable verified at {version}."
                : $" UCC executable update unverified ({detailVersion}). Check the selected file. A different copy may have changed.";
            return (exit, updated, note, true, updated);
        }
        catch (Exception ex) { return (-1, false, ex.Message, false, null); }
    }
}
