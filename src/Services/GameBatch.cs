using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace UltimateControlCenter.Services;

public sealed partial class UniversalGameUpdaterService
{
    internal sealed record DownloadOffer(string Id, string Name, string Label, string Url, long Bytes,
        string Version, string Stamp, string Source, string Digest, bool Delta);

    private static readonly HttpClient PackageClient = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        UseCookies = false
    }) { Timeout = Timeout.InfiniteTimeSpan };
    private readonly SemaphoreSlim _batchGate = new(1, 1);
    private string _lastBatchNote = "";

    internal static bool WithinBudget(long size, double capGb) =>
        size > 0 && double.IsFinite(capGb) && capGb >= 0 && (capGb == 0 || size <= capGb * 1_000_000_000d);

    internal static DownloadOffer? DownloadChoice(string id, string name, string stamp, string repo, double capGb, bool full,
        IReadOnlyList<UpstreamUpdateCandidate> candidates, out string why)
    {
        why = "Review package size, identity and source individually.";
        if (stamp.Length == 0 || !Regex.IsMatch(repo, @"^[A-Za-z0-9._-]+/[A-Za-z0-9._-]+$")) return null;
        var choices = new List<DownloadOffer>();
        foreach (var c in candidates)
        {
            if (!c.IsNewerThanLocal || c.Kind != "github-release" || c.Links.Count != 1 || string.IsNullOrEmpty(c.DetectedVersion))
                continue;
            string url = c.Links[0].Uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != "https" || u.Host != "github.com" ||
                !u.AbsolutePath.StartsWith($"/{repo}/releases/download/", StringComparison.OrdinalIgnoreCase) ||
                !Regex.IsMatch(u.AbsolutePath, @"(?i)\.(zip|7z|rar)$")) continue;
            if (!full && !c.IsPatchOnly) { why = "No explicit patch package."; continue; }
            if (!WithinBudget(c.SizeBytes, capGb)) { why = c.SizeBytes <= 0 ? "Package size unknown." : "Above the size limit."; continue; }
            choices.Add(new(id, name, c.ReleaseTitle, url, c.SizeBytes, c.DetectedVersion, stamp, repo, c.AssetDigest, c.IsPatchOnly));
        }
        var best = choices.Where(x => x.Delta).ToArray();
        if (best.Length == 0) best = choices.ToArray();
        if (best.Length > 1) why = "Multiple builds available. Choose the correct variant individually.";
        return best.Length == 1 ? best[0] : null;
    }

    private async Task DownloadReviewedAsync(DownloadOffer offer, InPlaceUpgradeJobStatus job)
    {
        string? pending = null, owned = null;
        try
        {
            if (!CurrentInstall(job.GameId, job.TargetStamp)) throw new IOException("Installation changed. Review again.");
            CheckTarget(job.InstallDir);
            string destination = ReviewedFiles.Below(job.InstallDir, ".ucc-update-dl/" + job.Id);
            if (Directory.Exists(destination)) throw new IOException("Package destination already exists.");
            pending = destination;
            Directory.CreateDirectory(pending);
            string file = ReviewedFiles.Below(pending, "package" + Path.GetExtension(new Uri(offer.Url).AbsolutePath));
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_autoCts.Token);
            timeout.CancelAfter(TimeSpan.FromHours(4));
            using var request = new HttpRequestMessage(HttpMethod.Get, offer.Url);
            request.Headers.UserAgent.ParseAdd(AppVersionInfo.UserAgent);
            using var response = await PackageClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength != offer.Bytes) throw new IOException("Package size changed. Download canceled.");
            await using (var input = await response.Content.ReadAsStreamAsync(timeout.Token))
            await using (var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                owned = file;
                byte[] buffer = new byte[131072];
                long total = 0;
                while (true)
                {
                    int n = await input.ReadAsync(buffer, timeout.Token);
                    if (n == 0) break;
                    total += n;
                    if (total > offer.Bytes) throw new IOException("Package exceeded its reviewed size.");
                    await output.WriteAsync(buffer.AsMemory(0, n), timeout.Token);
                    job.ProgressPct = 24d * total / offer.Bytes;
                }
                if (total != offer.Bytes) throw new IOException("Incomplete package. No game files changed.");
            }
            if (!string.IsNullOrWhiteSpace(offer.Digest) &&
                !string.Equals("sha256:" + ReviewedFiles.Hash(file), offer.Digest, StringComparison.OrdinalIgnoreCase))
                throw new IOException("The downloaded file differs from the published checksum.");
            await ApplyLocalArchiveOrFolderInPlaceInternalAsync(job, job.PreviousVersion, file, true);
        }
        catch (Exception ex)
        {
            job.Phase = "Error";
            job.Detail = ex.Message;
            job.IsError = true;
            job.FinishedAt = DateTime.Now.ToString("HH:mm:ss");
        }
        finally
        {
            // Only the extracted preview is needed after a batch transfer.
            if (pending != null) try
            {
                var dir = ReviewedFiles.Below(job.InstallDir, ".ucc-update-dl/" + job.Id);
                if (owned != null && ReviewedFiles.Below(dir, Path.GetFileName(owned)) == owned) File.Delete(owned);
                if (Directory.Exists(dir)) Directory.Delete(dir, false);
            }
            catch (Exception ex) { job.Detail += " Download cleanup needs attention: " + ex.Message; }
        }
    }

    internal static string DropStamp(string file)
    {
        var info = new FileInfo(file);
        return info.Exists ? $"{info.Length}:{info.LastWriteTimeUtc.Ticks}:{info.CreationTimeUtc.Ticks}" : "";
    }

    internal static bool AlreadyReviewed(InPlaceUpgradeJobStatus job, string path, string stamp, bool manual) =>
        string.Equals(job.SourcePath, path, StringComparison.OrdinalIgnoreCase) &&
        (job.Phase == "Extracting" || (job.SourceStamp == stamp && !(manual && job.Phase is ("Canceled" or "Error"))));

    public async Task<object> BatchAutoPatchReadyGamesAsync(double? maxSizeGbOverride = null,
        bool includeFullBuilds = false, bool patchesOnly = true, string? approved = null)
    {
        if (!await _batchGate.WaitAsync(0)) return new { ok = false, message = "Another package review is active." };
        try
        {
            double limit;
            lock (_lock) limit = _ledger.Automation.MaxAutoPatchSizeGb;
            if (maxSizeGbOverride is > 0) limit = limit == 0 ? maxSizeGbOverride.Value : Math.Min(limit, maxSizeGbOverride.Value);
            bool full = includeFullBuilds && !patchesOnly;
            var inventory = JsonSerializer.SerializeToNode(GetInstalledGamesUpdateInventory("all", forceRefresh: true));
            var offers = new List<DownloadOffer>();
            var targets = new Dictionary<string, (string Dir, string Version)>(StringComparer.OrdinalIgnoreCase);
            var skipped = new List<string>();
            foreach (var g in (inventory?["games"]?.AsArray() ?? []).OfType<JsonObject>().OrderBy(x => x["id"]?.ToString(), StringComparer.Ordinal))
            {
                if (g["ignoreUpdates"]?.GetValue<bool>() == true || g["hasUpdate"]?.GetValue<bool>() != true) continue;
                string id = g["id"]!.ToString(), name = g["name"]!.ToString();
                if (g["channel"]?.ToString() is "Steam" or "Epic" || g["gogGalaxyManaged"]?.GetValue<bool>() == true)
                {
                    skipped.Add($"{name} · use the store client. Download size controlled by launcher.");
                    continue;
                }
                if (_upgradeJobs.Values.Any(j => j.GameId == id && j.FinishedAt == null && !j.IsError))
                {
                    skipped.Add($"{name} · active job or preview.");
                    continue;
                }
                var evidence = g["upstream"]?.Deserialize<CachedUpstreamCheckResult>(JsonOpts);
                string target = g["targetStamp"]?.ToString() ?? "";
                if (evidence == null || !MatchesReview(target, evidence.TargetStamp) ||
                    !DateTime.TryParse(evidence.CheckedAtIso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var when) ||
                    when < DateTime.Now.AddHours(-24) || when > DateTime.Now.AddMinutes(2))
                {
                    skipped.Add($"{name} · refresh version evidence.");
                    continue;
                }
                var package = DownloadChoice(id, name, target, g["gitHubRepo"]?.ToString() ?? "", limit, full, evidence.Candidates, out string why);
                if (package == null) { skipped.Add($"{name} · {why}"); continue; }
                offers.Add(package);
                targets[id] = (g["installDir"]!.ToString(), g["localVersion"]?.ToString() ?? "");
            }
            string review = ReviewedFiles.Digest(new { limit, full, offers });
            string message = $"{offers.Count} packages for review · {skipped.Count} require individual checks.";
            _lastBatchNote = message;
            if (string.IsNullOrEmpty(approved))
                return new { ok = true, review, limit, message, skipped,
                    offers = offers.Select(x => new { x.Id, x.Name, x.Label, x.Bytes, x.Source, x.Delta, x.Version, x.Digest }) };
            if (review != approved || offers.Count == 0) return new { ok = false, message = "Package list changed. Review again." };
            var jobs = new List<(DownloadOffer Offer, InPlaceUpgradeJobStatus Job)>();
            foreach (var package in offers)
            {
                var job = new InPlaceUpgradeJobStatus
                {
                    GameId = package.Id, GameName = package.Name, InstallDir = targets[package.Id].Dir,
                    TargetStamp = package.Stamp, TargetVersion = package.Version, PreviousVersion = targets[package.Id].Version,
                    SourceLabel = package.Source, Phase = "Queued", Detail = package.Label
                };
                _upgradeJobs[job.Id] = job;
                jobs.Add((package, job));
            }
            _ = Task.Run(async () =>
            {
                foreach (var pair in jobs)
                {
                    pair.Job.Phase = "Downloading";
                    await DownloadReviewedAsync(pair.Offer, pair.Job);
                }
            });
            return new { ok = true, startedCount = offers.Count, message = $"Queued {offers.Count} downloads. Review file changes in Update Jobs." };
        }
        finally { _batchGate.Release(); }
    }
}
