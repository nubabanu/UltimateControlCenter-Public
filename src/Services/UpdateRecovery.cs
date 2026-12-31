using System.Diagnostics;
using System.Text.Json;

namespace UltimateControlCenter.Services;

public sealed record UpdateOperation(string Id, string Kind, GameUpdateHistoryRecord Record, string Attempt,
    string Stamp, string JobId = "", int ProcessId = 0, long StartedTicks = 0);

public sealed partial class UniversalGameUpdaterService
{
    private string _ledgerFailure = "";

    internal static GameUpdatesLedgerStore ReadUpdatesLedger(string path)
    {
        string raw;
        try { raw = File.ReadAllText(path); }
        catch (FileNotFoundException) { return new(); }
        using var doc = JsonDocument.Parse(raw);
        if (!doc.RootElement.EnumerateObject().Any(x => x.Name.Equals("history", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Missing history.");
        var state = JsonSerializer.Deserialize<GameUpdatesLedgerStore>(raw, JsonOpts);
        if (state is not { History: not null, Pending: not null, Automation: not null, CustomOverrides: not null, StampedVersions: not null }
            || state.History.Any(x => x == null || string.IsNullOrEmpty(x.Id))
            || state.Pending.Any(x => x?.Record == null || !Path.IsPathFullyQualified(x.Record.InstallDir) ||
                string.IsNullOrWhiteSpace(x.Id) || x.Kind is not ("patch" or "undo" or "restore" or "installer")))
            throw new InvalidDataException("Incomplete update ledger.");
        return state;
    }

    private void EnsureLedgerAvailable()
    {
        if (_ledgerFailure.Length != 0) throw new IOException(_ledgerFailure);
    }

    internal static bool Reserved(GameUpdatesLedgerStore state, string install)
    {
        if (state.Pending.Count == 0) return false;
        static string Root(string dir) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)) + Path.DirectorySeparatorChar;
        string root = Root(install);
        return state.Pending.Any(p =>
        {
            string target = Root(p.Record.InstallDir);
            return root.StartsWith(target, StringComparison.OrdinalIgnoreCase) || target.StartsWith(root, StringComparison.OrdinalIgnoreCase);
        });
    }

    private void CheckReservation(string root)
    {
        lock (_lock)
        {
            EnsureLedgerAvailable();
            if (Reserved(_ledger, root))
                throw new IOException("An installer or recovery is pending for this installation. Review it in Update Jobs first.");
        }
    }

    // Publish in-memory state only after its atomic replacement succeeds.
    internal static GameUpdatesLedgerStore SaveOperation(GameUpdatesLedgerStore current, UpdateOperation op,
        string path, bool? completed = null)
    {
        var next = current.Copy();
        int pending = next.Pending.FindIndex(x => x.Id == op.Id);
        if (completed == null)
        {
            if (pending >= 0) next.Pending[pending] = op;
            else
            {
                if (Reserved(current, op.Record.InstallDir)) throw new IOException("Installation already reserved.");
                next.Pending.Add(op);
            }
        }
        else
        {
            if (pending < 0) throw new IOException("Operation already reconciled. Refresh Update Jobs.");
            next.Pending.RemoveAt(pending);
            if (completed == true && op.Kind == "patch")
            {
                if (!next.History.Any(h => h.Id == op.Record.Id)) next.History.Insert(0, op.Record);
            }
            if (completed == true && op.Kind == "undo")
            {
                int index = next.History.FindIndex(h => h.Id == op.Record.Id);
                if (index < 0) throw new IOException("Original update record unavailable.");
                var record = next.History[index].Copy();
                record.CanRollback = false;
                record.UndoAttempt = op.Attempt;
                record.ShieldSummaryNote = $"Undone. {record.FilesUpdated} changes reversed and verified.";
                next.History[index] = record;
            }
        }
        ReviewedFiles.Save(path, next);
        return next;
    }

    private void PersistOperation(UpdateOperation op, bool? completed = null)
    {
        lock (_lock)
        {
            EnsureLedgerAvailable();
            _ledger = SaveOperation(_ledger, op, _ledgerPath, completed);
            _cachedInventoryAll = null;
            if (completed == null) return;
            _scanCache.Remove(op.Record.GameId);
            SaveScanCacheLocked();
        }
    }

    private static string AttemptPath(UpdateOperation op) =>
        ReviewedFiles.Below(CheckShield(op.Record.InstallDir, op.Record.ShieldBackupDir, op.Record.GameId), op.Attempt);

    private bool FinalizeReceipt(UpdateOperation op)
    {
        string path = AttemptPath(op);
        if (!File.Exists(ReviewedFiles.Below(path, "complete.json"))) return false;
        _ = ReviewedFiles.Load(path, op.Record.InstallDir, op.Stamp);
        PersistOperation(op, true);
        if (_upgradeJobs.TryGetValue(op.JobId, out var job))
        {
            job.Phase = "FilesVerified";
            job.Detail = op.Record.ShieldSummaryNote;
            job.ProgressPct = 100;
            job.Plan = null;
            job.IsError = false;
            job.FinishedAt = DateTime.Now.ToString("HH:mm:ss");
        }
        return true;
    }

    // Reindex finished operations when Update Center opens. No game files are changed by reconciliation.
    private void ReconcileReceipts()
    {
        if (!_patchGate.Wait(0)) return;
        try
        {
            UpdateOperation[] pending;
            lock (_lock) pending = _ledger.Pending.Where(p => p.Kind != "installer").ToArray();
            foreach (var op in pending)
            {
                try { FinalizeReceipt(op); }
                catch (Exception) { /* Offline volume, invalid receipt or failed ledger save. Keep the pending review. */ }
            }
        }
        finally { _patchGate.Release(); }
    }

    private void CommitReviewed(UpdateOperation op, FileReview plan, string approved)
    {
        string path = AttemptPath(op);
        PersistOperation(op);
        try { ReviewedFiles.Commit(plan, approved, path); }
        catch
        {
            try
            {
                if (ReviewedFiles.Interrupted(path, plan.Folder, op.Stamp) == null)
                    PersistOperation(op, false);
            }
            catch (Exception) { /* Keep reservation until review. */ }
            throw;
        }
        try { PersistOperation(op, true); }
        catch (Exception ex)
        {
            throw new IOException($"Files verified. Saving update history failed. Reopen Update Jobs to retry without applying files again. {ex.Message}", ex);
        }
    }

    private object ReviewInstallerExit(UpdateOperation op, string? approved)
    {
        if (_upgradeJobs.TryGetValue(op.JobId, out var job) && job.Phase == "InstallerRunning")
            throw new IOException("Wait for the installer to exit.");
        if (op.ProcessId > 0)
        {
            try
            {
                using var process = Process.GetProcessById(op.ProcessId);
                if (!process.HasExited && (op.StartedTicks == 0 || process.StartTime.ToUniversalTime().Ticks == op.StartedTicks))
                    throw new IOException("The installer is still running.");
            }
            catch (ArgumentException) { /* No process with this ID. */ }
        }
        var game = _gamesCoop.GetAllGames(forceReload: true).SingleOrDefault(g =>
            g["isInstalled"]?.GetValue<bool>() == true && g["id"]?.ToString() == op.Record.GameId &&
            string.Equals(Path.TrimEndingDirectorySeparator(g["dir"]?.ToString() ?? ""),
                Path.TrimEndingDirectorySeparator(op.Record.InstallDir), StringComparison.OrdinalIgnoreCase));
        string? exe = game?["exe"]?.ToString();
        string stamp = TargetIdentity(op.Record.InstallDir, exe);
        if (stamp.Length == 0) throw new IOException("Cannot verify the installation. Refresh the game library first.");
        string review = ReviewedFiles.Digest(new {op.Id, stamp});
        if (string.IsNullOrEmpty(approved))
            return new {ok = true, confirmExit = true, review, message = $"{op.Record.GameName}\n{exe}\nConfirm the installer and all its child windows have closed. This releases the installation without claiming a successful update."};
        if (approved != review) throw new IOException("Installation changed. Review it again.");
        PersistOperation(op, false);
        if (job != null) job.Detail = "Installer exit reviewed. Rescan the game to check its version.";
        return new {ok = true, message = "Released. Rescan the game to check its version."};
    }

    public object ReviewRecovery(string id, string? approved)
    {
        if (!_patchGate.Wait(0)) return new {ok = false, message = "Another file operation is active."};
        try
        {
            UpdateOperation op;
            lock (_lock)
                op = _ledger.Pending.SingleOrDefault(p => p.Id == id) ?? throw new IOException("Already reconciled. Refresh Update Jobs.");
            string root = op.Record.InstallDir;
            if (op.Kind != "installer" && FinalizeReceipt(op)) return new { ok = true, message = "History reconciled. No game files changed." };
            CheckIdle(root);
            if (op.Kind == "installer") return ReviewInstallerExit(op, approved);
            string path = AttemptPath(op);
            var repair = ReviewedFiles.Interrupted(path, root, op.Stamp);
            if (repair != null)
            {
                if (string.IsNullOrEmpty(approved))
                    return Preview(repair, $"Reverse interrupted {op.Kind} · {op.Record.GameName}", ReviewedFiles.Conflicts(repair));
                ReviewedFiles.Commit(repair, approved, ReviewedFiles.Attempt(path, "repair"));
            }
            PersistOperation(op, false);
            return new { ok = true, message = "No outstanding changes from this attempt. Review the original operation again." };
        }
        catch (Exception ex) { return new { ok = false, message = ex.Message }; }
        finally { _patchGate.Release(); }
    }
}
