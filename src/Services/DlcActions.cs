using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace UltimateControlCenter.Services;

// A launcher request, a manifest observation, and an account assertion are three distinct facts.
public sealed partial class DlcAndIntegrityService
{
    internal sealed record Delivery(string Id, string Name, string Store, string State, string Detail, string Target, DateTimeOffset At, string Parent = "", string GameDir = "");
    internal sealed record SteamRequest(string Id, string Parent, string GameDir);
    internal sealed record ChangeFile(string From, string To, long Bytes, string Sha256);
    internal sealed record Change(string Id, string Root, string Title, ChangeFile[] Files, string State, DateTimeOffset At, string Detail);
    private readonly Lock _journalLock = new();
    private string Records => Path.Combine(_ccDir, "dlc-actions");
    internal Action<string>? DispatchOverride { get; set; }
    internal DlcAndIntegrityService(ProcessRunner runner, string isolatedRoot) : this(runner)
    {
        _ccDir = isolatedRoot;
        _dlcMetaCachePath = Path.Combine(isolatedRoot, "dlc-metadata-cache.json");
        _dlcMetaCache.Clear();
        LoadDlcMetaCache();
    }

    private void SaveRecord<T>(string file, T data)
    {
        Directory.CreateDirectory(Records);
        AtomicJsonStore.WriteJson(Path.Combine(Records, file + ".json"), data);
    }
    private T? ReadRecord<T>(string file) where T : class
    {
        string path = Path.Combine(Records, file + ".json");
        // A previous policy may permit a request that the current policy forbids.
        if (file == "policy")
        {
            if (!File.Exists(path) && !File.Exists(path + ".prev")) return null;
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path)) ?? throw new JsonException("Invalid DLC policy.");
        }
        string? text = AtomicJsonStore.ReadTextOrRecoverPrev(path);
        return text == null ? null : JsonSerializer.Deserialize<T>(text);
    }
    private IEnumerable<T> Recent<T>(string prefix) where T : class
    {
        if (!Directory.Exists(Records)) yield break;
        foreach (var f in Directory.EnumerateFiles(Records, prefix + "-*.json").OrderByDescending(File.GetLastWriteTimeUtc))
        {
            T? item;
            try { item = ReadRecord<T>(Path.GetFileNameWithoutExtension(f)); }
            catch (Exception e) when (e is IOException or JsonException) { continue; }
            if (item != null) yield return item;
        }
    }

    public object DlcActivity(int take)
    {
        lock (_journalLock)
        {
            int limit = Math.Clamp(take, 1, 2000);
            return new
            {
                ok = true, directory = Records,
                deliveries = Recent<Delivery>("request").Take(limit).ToArray(),
                changes = Recent<Change>("change").Take(limit).ToArray(),
                reversible = Recent<Change>("change").Where(c => c.State is "Applied" or "Interrupted").ToArray()
            };
        }
    }

    internal sealed record DeliveryPreference(bool StoreOnly);
    public object DlcPolicy(bool? storeOnly)
    {
        lock (_journalLock)
        {
            if (storeOnly.HasValue) SaveRecord("policy", new DeliveryPreference(storeOnly.Value));
            return new { ok = true, storeOnly = ReadRecord<DeliveryPreference>("policy")?.StoreOnly ?? false };
        }
    }

    internal static bool ValidId(string? id) => id != null && Regex.IsMatch(id, @"\A[1-9][0-9]{0,9}\z") && uint.TryParse(id, out _);
    internal static bool GogLink(string? link) =>
        Uri.TryCreate(link, UriKind.Absolute, out var u) && u.Scheme == "https" && u.IsDefaultPort &&
        u.UserInfo.Length == 0 && u.Host is "www.gog.com" or "gog.com" && u.Query.Length == 0 && u.Fragment.Length == 0 &&
        Regex.IsMatch(u.AbsolutePath, @"^/(?:[a-z]{2}(?:-[a-z]{2})?/)?game/[a-zA-Z0-9_-]+/?$");

    public object ClaimOrInstallOfficialFreeDlc(string dlcAppId, string store = "Steam", string? storeUrl = null,
        bool userReportedOwned = false, string parent = "", string gameDir = "")
    {
        var item = DispatchDlc(dlcAppId, store, storeUrl, userReportedOwned, parent, gameDir);
        return new { ok = item.State == "Requested", message = item.Detail, item };
    }
    internal Delivery DispatchDlc(string id, string store = "Steam", string? link = null, bool reported = false, string parent = "", string gameDir = "")
    {
        string key = "request-" + Guid.NewGuid().ToString("N");
        string target = "", label = "";
        store = store.Trim();
        bool gog = store.Equals("GOG", StringComparison.OrdinalIgnoreCase);
        var item = new Delivery(id.Length <= 24 && Regex.IsMatch(id, @"^[\w-]+$") ? id : "", "", gog ? "GOG" : "Steam",
            "Rejected", "", "", DateTimeOffset.UtcNow, ValidId(parent) ? parent : "", ValidId(parent) && Path.IsPathFullyQualified(gameDir) ? gameDir : "");
        Delivery Finish(string state, string detail)
        {
            var result = item with { State = state, Detail = detail, Target = target, Name = label };
            SaveRecord(key, result);
            return result;
        }
        lock (_journalLock)
        {
            if (gog)
            {
                if (!GogLink(link)) return Finish("Rejected", "Open the official GOG library to select this add-on.");
                target = link!;
                label = new Uri(target).Segments.Last().Trim('/');
            }
            else
            {
                if (!store.Equals("Steam", StringComparison.OrdinalIgnoreCase) || !ValidId(id)) return Finish("Rejected", "Unsupported store or invalid Steam DLC ID.");
                if (ReadRecord<DeliveryPreference>("policy")?.StoreOnly == true)
                    return Finish("Rejected", "Store only is enabled in the DLC dashboard. No download requested.");
                CachedSteamDlcMeta? known;
                lock (_lock) _dlcMetaCache.TryGetValue(id, out known);
                if (known == null || known.AppId != id || DateTimeOffset.UtcNow.ToUnixTimeSeconds() - known.CachedAtUnix is < 0 or > 259200)
                    return Finish("Rejected", "Refresh this game's catalog before requesting a download.");
                label = known.Name;
                if (!known.IsFree && !reported) return Finish("Rejected", "Check your license in Steam first. UCC has no account entitlement for this item.");
                target = $"steam://install/{id}";
            }
            Finish("Pending", "Dispatch started. The outcome is unknown.");
            try
            {
                if (DispatchOverride != null) DispatchOverride(target);
                else _runner.LaunchDetached(target);
            }
            catch (Exception e)
            {
                return Finish("Failed", $"The launcher request failed ({e.GetType().Name}). Check the default app.");
            }
            return Finish("Requested", gog ? "GOG store page requested. Complete installation in your account."
                : (reported ? "Ownership reported by you. " : "") + "Request sent to Steam. License and installation unverified.");
        }
    }

    public object ClaimAllFreeSteamDlcs(List<string> dlcAppIds) =>
        RequestFreeListings(dlcAppIds.Select(id => new SteamRequest(id, "", "")));

    internal object RequestFreeListings(IEnumerable<SteamRequest> entries)
    {
        var ids = entries.Distinct().ToArray();
        if (ids.Length is < 1 or > 20) return new { ok = false, message = "Select 1–20 DLCs per request. Nothing sent." };
        var results = ids.Select(r => DispatchDlc(r.Id, parent:r.Parent, gameDir:r.GameDir)).ToArray();
        int sent = results.Count(d => d.State == "Requested");
        return new { ok = sent == ids.Length, results, message = $"{sent}/{ids.Length} requested. Installation unverified. Review each result in DLC activity." };
    }

    public object CheckDelivery(string parent, string id, string gameDir = "")
    {
        if (!ValidId(parent) || !ValidId(id)) return new { ok = false, message = "Choose a Steam game and add-on." };
        if (string.IsNullOrWhiteSpace(gameDir) || !Path.IsPathFullyQualified(gameDir))
            return new {ok=false,message="No installation was attached. Choose the game in the catalog before rechecking."};
        var (acf, installed, shared) = ReadSteamAppManifestDepots(parent, gameDir);
        bool match = installed.ContainsKey(id) || shared.Contains(id);
        var item = new Delivery(id, "Manifest check", "Steam", match ? "Depot match · unverified" : "Unverified",
            (acf.Length == 0 ? "Base-game manifest unavailable." : match ? "Matching depot number found." : "No matching depot number.") +
            " Check Steam Properties → DLC for the actual status. A depot ID alone proves neither ownership nor installation.",
            Path.GetFileName(acf), DateTimeOffset.UtcNow, parent, gameDir);
        lock (_journalLock) SaveRecord("request-" + Guid.NewGuid().ToString("N"), item);
        return new { ok = true, message = item.Detail, item };
    }

    private static string Digest(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
    private static string CheckedPath(string root, string rel)
    {
        string basePath = Path.GetFullPath(root).TrimEnd('\\','/');
        if (Path.IsPathRooted(rel) || rel.Contains(':') || rel.Split('\\','/').Any(p => p is "" or "." or ".."))
            throw new IOException("Choose a relative path inside the game.");
        string file = Path.GetFullPath(Path.Combine(basePath, rel));
        if (!file.StartsWith(basePath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Outside game.");
        for (string? p = file; p != null; p = Path.GetDirectoryName(p))
            if ((Directory.Exists(p) || File.Exists(p)) && File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Linked paths cannot be changed.");
        return file;
    }
    private static string Token(string root, ChangeFile[] files) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { root, files })));

    private object ChangePack(string root, string game, string active, bool enabled, bool preview, string? approved)
    {
        lock (_journalLock)
        {
            const string off = ".ucc_disabled";
            List<ChangeFile> changes = [];
            List<string> candidates = [active];
            if (Path.GetExtension(active).Equals(".pak", StringComparison.OrdinalIgnoreCase))
                candidates.AddRange([Path.ChangeExtension(active, ".utoc"), Path.ChangeExtension(active, ".ucas")]);
            foreach (var path in candidates)
            {
                string rel = Path.GetRelativePath(root, path);
                string from = enabled ? rel + off : rel;
                string to = enabled ? rel : rel + off;
                string src = CheckedPath(root, from), dst = CheckedPath(root, to);
                if (File.Exists(src) && (File.Exists(dst) || Directory.Exists(dst)))
                    return new { ok = false, message = $"Conflict at {to}. Nothing changed." };
                if (File.Exists(src)) changes.Add(new(from, to, new FileInfo(src).Length, Digest(src)));
            }
            ChangeFile[] files = changes.ToArray();
            if (files.Length == 0) return new { ok = false, message = "No matching change. Refresh the selection." };
            string token = Token(root, files);
            if (preview) return new { ok = true, root, files, token, backupRoot = Records };
            if (approved != null && approved != token) return new { ok = false, message = "Files changed since preview. Review again." };
            var job = new Change(Guid.NewGuid().ToString("N"), root, game, files, "Preparing", DateTimeOffset.UtcNow, "");
            return RunChange(job, false);
        }
    }

    public object UndoDlc(string id, bool preview, string? approved)
    {
        lock (_journalLock)
        {
            if (!Guid.TryParseExact(id, "N", out _)) return new { ok = false, message = "Invalid action." };
            var job = ReadRecord<Change>("change-" + id);
            if (job == null || job.Id != id || job.State is not ("Applied" or "Interrupted"))
                return new { ok = false, message = "No reversible change." };
            if (Wave4SemanticMediaAndHardwareService.DetectAntiCheatProtection(job.Title, job.Root).Item1)
                return new { ok = false, message = "Anti-cheat protection detected. Restore blocked." };
            var reverse = job.Files.Select(f => new ChangeFile(f.To, f.From, f.Bytes, f.Sha256)).ToArray();
            string token = Token(job.Root, reverse);
            if (preview) return new { ok = true, root = job.Root, files = reverse, token, backupRoot = Records };
            if (token != approved) return new { ok = false, message = "Review the restore plan again." };
            return RunChange(job, true);
        }
    }

    private object RunChange(Change job, bool undo)
    {
        string key = "change-" + job.Id;
        string folder = Path.Combine(Records, job.Id);
        List<(string Source, string Dest, bool Copied)> moved = [];
        string Backup(int n) => CheckedPath(folder, n + ".bak");
        void Record(string state, string detail) => SaveRecord(key, job with { State = state, Detail = detail });
        try
        {
            if (!undo) Directory.CreateDirectory(folder);
            for (int i = 0; i < job.Files.Length; i++)
            {
                var f = job.Files[i];
                string file = f.From.EndsWith(".ucc_disabled", StringComparison.OrdinalIgnoreCase) ? f.To : f.From;
                string ext = Path.GetExtension(file);
                if (!(f.From + ".ucc_disabled" == f.To || f.To + ".ucc_disabled" == f.From) ||
                    (!AllowedLocalDlcToggleExtensions.Contains(ext) && ext is not (".utoc" or ".ucas")) ||
                    ForbiddenDrmOrSystemNameTokens.Any(t => Path.GetFileName(file).Contains(t, StringComparison.OrdinalIgnoreCase)) ||
                    ProtectedCoreBasePackPrefixes.Any(t => Path.GetFileName(file).StartsWith(t, StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("Unsupported pack.");
                string src = CheckedPath(job.Root, undo ? f.To : f.From);
                string dst = CheckedPath(job.Root, undo ? f.From : f.To);
                if (File.Exists(dst) || Directory.Exists(dst))
                {
                    if (undo && !File.Exists(src) && File.Exists(dst) && Digest(dst) == f.Sha256) continue;
                    throw new IOException("Destination occupied.");
                }
                if (File.Exists(src) && Digest(src) != f.Sha256) throw new IOException("Source changed.");
                if (!undo) File.Copy(src, Backup(i), false);
                if (Digest(Backup(i)) != f.Sha256) throw new IOException("Backup mismatch.");
            }
            Record("Interrupted", "Verify current files before continuing. Verified backups are available.");
            foreach (var (f, i) in job.Files.Select((f, i) => (f, i)))
            {
                string src = CheckedPath(job.Root, undo ? f.To : f.From);
                string dst = CheckedPath(job.Root, undo ? f.From : f.To);
                if (undo && !File.Exists(src) && File.Exists(dst) && Digest(dst) == f.Sha256) continue;
                bool copy = undo && !File.Exists(src);
                if (copy)
                {
                    string temporary = dst + "." + Guid.NewGuid().ToString("N") + ".restoring";
                    try
                    {
                        File.Copy(Backup(i), temporary, false);
                        if (Digest(temporary) != f.Sha256) throw new IOException("Restore verification failed.");
                        File.Move(temporary, dst, false);
                    }
                    finally
                    {
                        try { if (File.Exists(temporary)) File.Delete(temporary); }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                    }
                }
                else
                {
                    if (Digest(src) != f.Sha256) throw new IOException("File changed.");
                    File.Move(src, dst);
                }
                moved.Add((src, dst, copy));
                if (Digest(dst) != f.Sha256) throw new IOException("Verification failed.");
            }
            string message = $"{(undo ? "Restored" : "Applied")} and verified {job.Files.Length} file(s).";
            Record(undo ? "Restored" : "Applied", message);
            return new { ok = true, message, enabled = !job.Files[0].To.EndsWith(".ucc_disabled") != undo,
                changedCount = moved.Count, toggledFiles = moved.Select(m => Path.GetRelativePath(job.Root, m.Dest)), id = job.Id };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            bool complete = true;
            foreach (var m in moved.AsEnumerable().Reverse())
            {
                try { if (!m.Copied) File.Move(m.Dest, m.Source); else complete = false; }
                catch (Exception) { complete = false; }
            }
            string text = complete ? "Blocked or reverted. Check for changed files, conflicts or unavailable backups." : "Incomplete change. Check activity and backups.";
            Record(!complete ? "Interrupted" : undo ? job.State : "Failed", text);
            return new { ok = false, message = text };
        }
    }
}
