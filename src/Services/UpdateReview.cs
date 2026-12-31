using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace UltimateControlCenter.Services;

public sealed partial class UniversalGameUpdaterService
{
    private readonly SemaphoreSlim _patchGate = new(1, 1);

    private static string NewShield(string root) =>
        ReviewedFiles.Below(root, $".ucc-update-shield/{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}-{Guid.NewGuid():N}");

    private void CheckTarget(string root)
    {
        CheckReservation(root);
        CheckIdle(root);
    }

    private static void CheckIdle(string root)
    {
        if (!IsSafeGameDirectoryForInPlaceUpgrade(root, out string error)) throw new IOException(error);
        if (IsAnyProcessRunningInsideDirectory(root, out string exe)) throw new IOException($"Close {exe} before continuing.");
    }

    private static string CheckShield(string root, string shield, string id)
    {
        string leaf = Path.GetFileName(shield);
        string verified = ReviewedFiles.Below(root, ".ucc-update-shield/" + leaf);
        if (!string.Equals(Path.GetFullPath(shield), verified, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Backup is outside the selected installation.");
        var manifest = JsonNode.Parse(File.ReadAllText(ReviewedFiles.Below(verified, "shield-manifest.json")));
        if (!string.Equals(manifest?["gameId"]?.ToString(), id, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Backup belongs to a different game.");
        return verified;
    }

    private static object Preview(FileReview plan, string label, string[]? conflicts = null) => new
    {
        ok = true, requiresReview = true, label, directory = plan.Folder, review = plan.Stamp,
        conflicts = conflicts ?? [], kept = plan.Kept,
        changes = plan.Changes.Select(c => new { c.Action, c.Relative, c.Bytes, c.Before, c.After }),
        message = $"{label} · {plan.Changes.Count} changes · {plan.Kept.Count} protected."
    };

    private static bool PreserveExisting(string rel, string dest, string file)
    {
        if (rel.Split('\\', '/').Any(part => ProtectedInFolderSaveDirPatterns.Contains(part, StringComparer.OrdinalIgnoreCase)))
            return true;
        if (!File.Exists(dest)) return false;
        string leaf = Path.GetFileName(dest);
        if (ProtectedModFiles.Contains(leaf, StringComparer.OrdinalIgnoreCase) ||
            Regex.IsMatch(rel, @"(?i)(^|[\\/])(mods|reshade-shaders|BepInEx|plugins[\\/]modloader)([\\/]|$)|\.(asi|disabled|addon32|addon64|ini|cfg|sav|save)$"))
            return true;
        if (!UpscalerDllNameRx.IsMatch(leaf)) return false;
        int[] oldVersion = ParsePeVersionTuple(dest), newVersion = ParsePeVersionTuple(file);
        return newVersion.Length == 0 || oldVersion.Length == 0 || ComparePeVersionArrays(newVersion, oldVersion) <= 0;
    }

    private static async Task ExtractReviewedArchive(string path, string destination, CancellationToken token)
    {
        if (Directory.Exists(destination)) throw new IOException("The staging directory is already in use.");
        Directory.CreateDirectory(destination);
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".zip")
        {
            await ZipFile.ExtractToDirectoryAsync(path, destination, overwriteFiles: false, cancellationToken: token);
            return;
        }
        if (ext is not (".7z" or ".rar")) throw new IOException("Use a ZIP, 7z, RAR, EXE or folder.");
        string tool = HydraParityService.Get7ZipPath();
        if (string.IsNullOrEmpty(tool)) throw new IOException("7-Zip is required for 7z and RAR. See Companion Setup.");
        var start = new ProcessStartInfo(tool)
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardInput = true,
            ArgumentList = { "x", "-y", "-bso0", "-bsp0", "-o" + destination, "--", path }
        };
        using var child = Process.Start(start) ?? throw new IOException("Could not start 7-Zip.");
        child.StandardInput.Close();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(90));
        try { await child.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            if (!child.HasExited) child.Kill(entireProcessTree: true);
            throw new IOException("Extraction interrupted. No game files changed.");
        }
        if (child.ExitCode != 0) throw new IOException($"7-Zip code {child.ExitCode}. Partial output rejected.");
    }

    private static void DiscardOwnedStage(InPlaceUpgradeJobStatus job)
    {
        try
        {
            string dir = ReviewedFiles.Below(job.InstallDir, ".ucc-update-stage/" + job.Id);
            if (job.StagedAt != dir || !Directory.Exists(dir)) return;
            _ = ReviewedFiles.Walk(dir).Count();
            Directory.Delete(dir, true);
            job.StagedAt = null;
        }
        catch (Exception ex) { job.Detail += " Staging cleanup needs attention: " + ex.Message; }
    }

    private async Task<object> ApplyLocalArchiveOrFolderInPlaceInternalAsync(InPlaceUpgradeJobStatus job,
        string previousVersion, string archiveOrFolderPath, bool cleanupDownloadedSource)
    {
        try
        {
            string root = job.InstallDir;
            if (!CurrentInstall(job.GameId, job.TargetStamp)) throw new IOException("Installation changed. Refresh first.");
            CheckTarget(root);
            job.PreviousVersion = previousVersion;
            job.Phase = "Extracting";
            job.ProgressPct = 25;
            job.Detail = "Preparing a file preview. No game files will be replaced.";
            string source = Path.GetFullPath(archiveOrFolderPath);
            job.SourcePath = source;
            job.SourceStamp = DropStamp(source);
            string package = source;
            if (!File.Exists(source) && !Directory.Exists(source)) throw new IOException("Patch file or folder not found.");
            if (!cleanupDownloadedSource && (source.Equals(root, StringComparison.OrdinalIgnoreCase) ||
                source.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                root.StartsWith(Path.TrimEndingDirectorySeparator(source) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                throw new IOException("Choose a patch outside the installation and its parent folders.");
            string? installer = null;
            if (File.Exists(package))
            {
                if (Path.GetExtension(package).Equals(".exe", StringComparison.OrdinalIgnoreCase))
                    installer = package;
                else
                {
                    string dir = ReviewedFiles.Below(root, ".ucc-update-stage/" + job.Id);
                    if (Directory.Exists(dir)) throw new IOException("Stage ID already exists.");
                    job.StagedAt = dir;
                    await ExtractReviewedArchive(package, dir, _autoCts.Token);
                    package = dir;
                }
            }
            if (installer == null)
            {
                var files = ReviewedFiles.Walk(package).ToArray();
                if (files.Length == 0) throw new IOException("Empty update package. No changes were made.");
                var (main, setup) = HydraParityService.DetectPrimaryGameExecutable(package);
                if (setup || Regex.IsMatch(Path.GetFileName(main) ?? "", @"(?i)^(patch|update|setup).*\.exe$"))
                    installer = main;
                installer ??= files.FirstOrDefault(p => Regex.IsMatch(Path.GetFileName(p), @"(?i)^(setup|patch|update)([_. -].*)?\.exe$"));
            }
            if (installer != null)
            {
                job.InstallerHash = ReviewedFiles.Hash(installer);
                if (job.InstallerHash.Length == 0) throw new IOException("Installer disappeared.");
                job.PatchInstallerExe = installer;
                job.Phase = "ReadyForPatchInstaller";
                job.ProgressPct = 50;
                job.Detail = "External installer. Check its source and destination first. The wizard controls which files change. No automatic rollback.";
                return new { ok = true, requiresInteractivePatcher = true, upgradeJob = job, message = job.Detail };
            }
            var (aligned, subfolder) = AlignStagingToExistingGameDir(package, root);
            string context = ReviewedFiles.Digest(new { job.Id, job.GameId, job.TargetStamp, job.TargetVersion, source });
            var tuned = EnumerateInFolderTunedConfigFiles(root).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var plan = ReviewedFiles.Plan(root, aligned, subfolder, context,
                (rel, dst, src) => tuned.Contains(dst) || PreserveExisting(rel, dst, src));
            if (plan.Changes.Count == 0)
            {
                job.Phase = "Unchanged";
                job.Detail = $"No applicable changes. {plan.Kept.Count} protected. No update recorded.";
                job.FinishedAt = DateTime.Now.ToString("HH:mm:ss");
                DiscardOwnedStage(job);
                return new { ok = true, unchanged = true, message = job.Detail };
            }
            job.Plan = plan;
            job.Detail = $"Review {plan.Changes.Count} changes for {job.GameName} before applying. {plan.Kept.Count} protected.";
            job.ProgressPct = 55;
            job.Phase = "ReviewRequired";
            return new { ok = true, requiresReview = true, upgradeJob = job, message = job.Detail };
        }
        catch (Exception ex)
        {
            job.Phase = "Error";
            job.IsError = true;
            job.FinishedAt = DateTime.Now.ToString("HH:mm:ss");
            job.Detail = ex.Message;
            DiscardOwnedStage(job);
            return new { ok = false, message = job.Detail };
        }
    }

    private async Task<string> SnapshotExternal(string gameId, string name, string root)
    {
        var result = JsonSerializer.SerializeToNode(await _hydraParity.CreateSaveSnapshotAsync(gameId, name, "Game", root, "pre-update"));
        if (result?["ok"]?.GetValue<bool>() == true) return "External save snapshot created.";
        if (result?["emptySave"]?.GetValue<bool>() == true) return "No save data to back up in the detected folder.";
        if (result?["foundPaths"]?.GetValue<int>() == 0) return "No external save folder detected. No external backup.";
        throw new IOException(result?["message"]?.ToString() ?? "External save backup failed.");
    }

    public async Task<object> ReviewJobAsync(string id, string? approved, bool cancel)
    {
        if (!await _patchGate.WaitAsync(0)) return new { ok = false, message = "Another file operation is active." };
        try
        {
            if (!_upgradeJobs.TryGetValue(id, out var job) || job.Phase is not ("ReviewRequired" or "ReadyForPatchInstaller"))
                throw new IOException("This review is no longer available.");
            if (cancel)
            {
                job.Phase = "Canceled";
                job.Detail = "Discarded without changing the installation. Original package retained.";
                job.FinishedAt = DateTime.Now.ToString("HH:mm:ss");
                DiscardOwnedStage(job);
                job.Plan = null;
                return new { ok = true, message = job.Detail };
            }
            var plan = job.Plan ?? throw new IOException("Use the installer controls for this package.");
            if (!CurrentInstall(job.GameId, job.TargetStamp)) throw new IOException("Installation changed. Discard and review again.");
            CheckTarget(job.InstallDir);
            if (string.IsNullOrEmpty(approved)) return Preview(plan, job.GameName, ReviewedFiles.Conflicts(plan));
            if (approved != plan.Stamp) throw new IOException("Package or destination changed. Review again.");
            job.Phase = "BackingUpShield";
            try
            {
                string external = await SnapshotExternal(job.GameId, job.GameName, job.InstallDir);
                string dir = NewShield(job.InstallDir);
                var shield = CaptureModUpscalerConfigSaveShield(job.GameId, job.GameName, job.InstallDir, dir,
                    job.PreviousVersion, job.TargetVersion, false);
                CheckTarget(job.InstallDir);
                if (!CurrentInstall(job.GameId, job.TargetStamp)) throw new IOException("Game changed during backup.");
                job.ShieldDir = dir;
                job.Phase = "AligningAndMerging";
                job.ProgressPct = 75;
                var record = new GameUpdateHistoryRecord
                {
                    GameId = job.GameId, GameName = job.GameName, InstallDir = job.InstallDir,
                    PreviousVersion = job.PreviousVersion, NewVersion = job.TargetVersion,
                    ShieldBackupDir = dir, SourceLabel = job.SourceLabel, ChangesStamp = plan.Stamp,
                    ProtectedModsRestored = 0, ProtectedSavesPreserved = shield.ProtectedSaveRelPaths.Count,
                    ProtectedConfigsPreserved = shield.ProtectedConfigRelPaths.Count,
                    FilesUpdated = plan.Changes.Count, CanRollback = true, UpdatedAtIso = DateTime.Now.ToString("s"),
                    ShieldSummaryNote = $"{plan.Changes.Count} files verified. {plan.Kept.Count} protected. {external} Requested version unverified."
                };
                CommitReviewed(new(job.Id, "patch", record, "patch", plan.Stamp, job.Id), plan, approved);
                job.ProgressPct = 100;
                job.Phase = "FilesVerified";
                job.FinishedAt = DateTime.Now.ToString("HH:mm:ss");
                job.Detail = record.ShieldSummaryNote;
                job.Plan = null;
                DiscardOwnedStage(job);
                return new { ok = true, message = job.Detail };
            }
            catch (Exception ex)
            {
                lock (_lock) job.Phase = _ledger.Pending.Any(p => p.JobId == job.Id) ? "RecoveryPending" : "Error";
                job.IsError = true;
                job.Detail = ex.Message;
                throw;
            }
        }
        catch (Exception ex) { return new { ok = false, message = ex.Message }; }
        finally { _patchGate.Release(); }
    }

    internal static string InstallerOutcome(int? exitCode) => exitCode switch
    {
        0 => "ExitedUnverified",
        1223 or 1602 => "Canceled",
        null => "Unknown",
        _ => "Error"
    };

    public async Task<object> LaunchExtractedPatchInstaller(string jobId)
    {
        if (!await _patchGate.WaitAsync(0)) return new { ok = false, message = "Another file operation is active." };
        try
        {
            if (!_upgradeJobs.TryGetValue(jobId, out var job) || job.Phase != "ReadyForPatchInstaller" ||
                string.IsNullOrEmpty(job.PatchInstallerExe) || string.IsNullOrEmpty(job.InstallerHash) ||
                ReviewedFiles.Hash(job.PatchInstallerExe) != job.InstallerHash || !CurrentInstall(job.GameId, job.TargetStamp))
                throw new IOException("Installer or installation changed. Review again.");
            CheckTarget(job.InstallDir);
            string external = await SnapshotExternal(job.GameId, job.GameName, job.InstallDir);
            string dir = NewShield(job.InstallDir);
            CaptureModUpscalerConfigSaveShield(job.GameId, job.GameName, job.InstallDir, dir,
                job.PreviousVersion, job.TargetVersion, false);
            job.ShieldDir = dir;
            CheckTarget(job.InstallDir);
            if (ReviewedFiles.Hash(job.PatchInstallerExe) != job.InstallerHash || !CurrentInstall(job.GameId, job.TargetStamp))
                throw new IOException("Installer or installation changed during backup.");
            var op = new UpdateOperation(job.Id, "installer", new GameUpdateHistoryRecord
            {
                GameId = job.GameId, GameName = job.GameName, InstallDir = job.InstallDir, ShieldBackupDir = dir
            }, "", job.InstallerHash, job.Id);
            PersistOperation(op);
            Process? proc;
            try
            {
                proc = Process.Start(new ProcessStartInfo
                {
                    FileName = job.PatchInstallerExe, WorkingDirectory = Path.GetDirectoryName(job.PatchInstallerExe),
                    UseShellExecute = true
                });
            }
            catch
            {
                PersistOperation(op, false);
                throw;
            }
            if (proc == null)
            {
                job.Phase = "Unknown";
                job.Detail = "Windows did not return an installer process. Confirm it has exited in Update Jobs.";
                throw new IOException(job.Detail);
            }
            job.Phase = "InstallerRunning";
            job.Detail = $"Waiting for installer. {external} Destination and version are unverified.";
            try
            {
                op = op with { ProcessId = proc.Id };
                try { op = op with { StartedTicks = proc.StartTime.ToUniversalTime().Ticks }; }
                catch (Exception) { /* A short-lived or elevated wizard may not expose its start time. */ }
                PersistOperation(op);
            }
            catch (Exception) { job.Detail += " Installer identity could not be saved. Check Update Jobs if UCC exits."; }
            _ = ObserveInstaller(job, proc, op);
            return new { ok = true, message = job.Detail };
        }
        catch (Exception ex) { return new { ok = false, message = ex.Message }; }
        finally { _patchGate.Release(); }
    }

    private async Task ObserveInstaller(InPlaceUpgradeJobStatus job, Process proc, UpdateOperation op)
    {
        int? code = null;
        using (proc)
        {
            try
            {
                await proc.WaitForExitAsync(_autoCts.Token);
                code = proc.ExitCode;
            }
            catch (Exception) { /* Unavailable exit status is not success. */ }
        }
        job.Phase = InstallerOutcome(code);
        job.IsError = job.Phase == "Error";
        job.Detail = $"Installer exit {code?.ToString() ?? "unknown"}. Check the installed version again. No automatic restore or version change recorded.";
        job.FinishedAt = DateTime.Now.ToString("HH:mm:ss");
        try
        {
            if (code is 1223 or 1602) PersistOperation(op, false);
            else
            {
                // A setup stub may finish before the real wizard or a child process.
                job.Detail += " Confirm all installer windows have closed in Update Jobs.";
                lock (_lock) { _scanCache.Remove(job.GameId); SaveScanCacheLocked(); }
            }
        }
        catch (Exception ex) { job.Detail += " Check Update Jobs. " + ex.Message; }
    }

    internal static bool HasRollback(GameUpdateHistoryRecord record) =>
        !string.IsNullOrWhiteSpace(record.ChangesStamp) && !string.IsNullOrWhiteSpace(record.ShieldBackupDir) &&
        string.IsNullOrEmpty(record.UndoAttempt) &&
        File.Exists(Path.Combine(record.ShieldBackupDir, "patch", "complete.json")) &&
        !File.Exists(Path.Combine(record.ShieldBackupDir, "undo", "complete.json"));

    public object RollbackInPlaceUpdate(string id, string? approved)
    {
        if (!_patchGate.Wait(0)) return new { ok = false, message = "Another file operation is active." };
        try
        {
            GameUpdateHistoryRecord record;
            lock (_lock)
            {
                record = _ledger.History.FirstOrDefault(r => r.Id == id && HasRollback(r))
                    ?? throw new IOException("No complete rollback record. Earlier backups can be reviewed manually.");
                if (_ledger.History.TakeWhile(r => r != record).Any(r => (r.CanRollback || HasRollback(r)) &&
                    Path.TrimEndingDirectorySeparator(r.InstallDir).Equals(Path.TrimEndingDirectorySeparator(record.InstallDir), StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("Undo the newer patch to this installation first.");
            }
            CheckTarget(record.InstallDir);
            string root = CheckShield(record.InstallDir, record.ShieldBackupDir, record.GameId);
            string store = ReviewedFiles.Below(root, "patch");
            var original = ReviewedFiles.Load(store, record.InstallDir, record.ChangesStamp);
            var undo = ReviewedFiles.Reverse(original, store);
            if (string.IsNullOrEmpty(approved)) return Preview(undo, $"Undo · {record.GameName}", ReviewedFiles.Conflicts(undo));
            string attempt = Path.GetFileName(ReviewedFiles.Attempt(root, "undo"));
            CommitReviewed(new(Guid.NewGuid().ToString("N"), "undo", record, attempt, undo.Stamp), undo, approved);
            return new { ok = true, message = $"Undone. {undo.Changes.Count} changes reversed and verified." };
        }
        catch (Exception ex) { return new { ok = false, message = ex.Message }; }
        finally { _patchGate.Release(); }
    }

    private FileReview RestorePreview(string install, string shield, string id)
    {
        CheckTarget(install);
        CheckShield(install, shield, id);
        var data = JsonNode.Parse(File.ReadAllText(ReviewedFiles.Below(shield, "shield-manifest.json")))!;
        var plan = new FileReview(install, ReviewedFiles.Digest(new { id, shield }), [], []);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string rel, string category)
        {
            if (!paths.Add(rel)) return;
            string dest = ReviewedFiles.Below(install, rel), source = ReviewedFiles.Below(shield, category + "/" + rel);
            string before = ReviewedFiles.Hash(dest), after = ReviewedFiles.Hash(source);
            if (after.Length == 0) throw new IOException($"Backup missing: {rel}.");
            if (before == after) return;
            if (ReviewedFiles.Protected(rel) || (before.Length > 0 && (category == "upscalers" ||
                File.GetLastWriteTimeUtc(dest) > File.GetLastWriteTimeUtc(Path.Combine(shield, "shield-manifest.json")))))
            {
                plan.Kept.Add(rel);
                return;
            }
            plan.Changes.Add(new(rel, before, after, new FileInfo(source).Length, source));
        }
        foreach (string key in new[] { "protectedModRelPaths", "protectedConfigRelPaths" })
            foreach (var item in data[key]?.AsArray() ?? []) Add(item!.ToString(), "files");
        foreach (var item in data["protectedUpscalers"]?.AsArray() ?? [])
            Add((item?["RelPath"] ?? item?["relPath"])!.ToString(), "upscalers");
        return plan;
    }

    public object RestoreShieldedModsAndConfigs(string targetId, string? approved)
    {
        if (!_patchGate.Wait(0)) return new { ok = false, message = "Another file operation is active." };
        try
        {
            string game, dir, shield;
            GameUpdateHistoryRecord? record;
            lock (_lock) { record = _ledger.History.FirstOrDefault(h => h.Id == targetId); }
            if (_upgradeJobs.TryGetValue(targetId, out var job))
            {
                if (job.Phase == "InstallerRunning") throw new IOException("Wait for the patch installer to exit.");
                (game, dir, shield) = (job.GameId, job.InstallDir, job.ShieldDir ?? "");
            }
            else if (record != null) (game, dir, shield) = (record.GameId, record.InstallDir, record.ShieldBackupDir);
            else
            {
                var current = _gamesCoop.GetAllGames(forceReload: true).SingleOrDefault(g =>
                    g["id"]?.ToString() == targetId && g["isInstalled"]?.GetValue<bool>() == true);
                game = targetId;
                dir = current?["dir"]?.ToString() ?? throw new IOException("Current installation unavailable.");
                string root = ReviewedFiles.Below(dir, ".ucc-update-shield");
                shield = Directory.Exists(root) ? Directory.GetDirectories(root).Where(d => File.Exists(Path.Combine(d, "shield-manifest.json")))
                    .OrderByDescending(Path.GetFileName).FirstOrDefault() ?? "" : "";
            }
            if (shield.Length == 0) throw new IOException("No shield found. Take a snapshot first.");
            var plan = RestorePreview(dir, shield, game);
            if (string.IsNullOrEmpty(approved)) return Preview(plan, "Restore mods and settings · saves and newer edits stay untouched");
            string backup = ReviewedFiles.Attempt(shield, "restore");
            var target = new GameUpdateHistoryRecord
                { GameId = game, GameName = record?.GameName ?? job?.GameName ?? game, InstallDir = dir, ShieldBackupDir = shield };
            CommitReviewed(new(Guid.NewGuid().ToString("N"), "restore", target, Path.GetFileName(backup), plan.Stamp), plan, approved);
            _cachedInventoryAll = null;
            return new { ok = true, message = $"Verified {plan.Changes.Count} restored files. Previous files saved at {backup}. Version unverified." };
        }
        catch (Exception ex) { return new { ok = false, message = ex.Message }; }
        finally { _patchGate.Release(); }
    }

    public object DeleteShieldBackup(string? historyId)
    {
        if (!_patchGate.Wait(0)) return new { ok = false, message = "Another file operation is active." };
        try
        {
            List<GameUpdateHistoryRecord> records;
            lock (_lock) records = _ledger.History.Where(r => historyId == null ? HasRollback(r) : r.Id == historyId).ToList();
            int cleaned = 0;
            var failures = new List<string>();
            foreach (var record in records)
            {
                try
                {
                    CheckTarget(record.InstallDir);
                    string dir = CheckShield(record.InstallDir, record.ShieldBackupDir, record.GameId);
                    _ = ReviewedFiles.Walk(dir).Count();
                    Directory.Delete(dir, true);
                    if (Directory.Exists(dir)) throw new IOException("Backup still exists.");
                    lock (_lock) { record.CanRollback = false; record.ShieldBackupDir = ""; SaveLedgerLocked(); }
                    cleaned++;
                }
                catch (Exception ex) { failures.Add($"{record.GameName}: {ex.Message}"); }
            }
            return new { ok = cleaned > 0 && failures.Count == 0, cleaned, failures,
                message = $"Removed {cleaned} backups. {string.Join(" ", failures)}" };
        }
        finally { _patchGate.Release(); }
    }
}
