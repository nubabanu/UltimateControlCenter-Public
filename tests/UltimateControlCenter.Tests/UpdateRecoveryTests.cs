using System.Text.Json;
using UltimateControlCenter.Services;
using Xunit;
using Updates = UltimateControlCenter.Services.UniversalGameUpdaterService;

namespace UltimateControlCenter.Tests;

public sealed class UpdateRecoveryTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ucc-update-journal-");
    private readonly string _game;
    private readonly string _backup;
    private readonly string _ledger;
    private readonly FileReview _plan;
    private readonly UpdateOperation _patch;

    public UpdateRecoveryTests()
    {
        _game = _root.CreateSubdirectory("game").FullName;
        _ledger = Path.Combine(_root.FullName, "ledger.json");
        string source = _root.CreateSubdirectory("source").FullName;
        string shield = _root.CreateSubdirectory("shield").FullName;
        _backup = Path.Combine(shield, "patch");
        foreach (string file in new[] {"a.bin","b.bin"})
        {
            File.WriteAllText(Path.Combine(_game, file), "old");
            File.WriteAllText(Path.Combine(source, file), "new");
        }
        _plan = ReviewedFiles.Plan(_game, source, "", "test", (_,_,_) => false);
        _patch = new("request", "patch", new GameUpdateHistoryRecord
        {
            GameId = "game", InstallDir = _game, ShieldBackupDir = shield, ChangesStamp = _plan.Stamp,
            FilesUpdated = 2, CanRollback = true
        }, "patch", _plan.Stamp);
    }

    public void Dispose() => _root.Delete(true);

    [Fact]
    public void DurableReservationSurvivesFailedFinalSaveAndReplayDoesNotDuplicateHistory()
    {
        var pending = Updates.SaveOperation(new(), _patch, _ledger);
        ReviewedFiles.Commit(_plan, _plan.Stamp, _backup);
        string unavailable = Path.Combine(_root.FullName, "missing-directory", "ledger.json");
        Assert.ThrowsAny<IOException>(() => Updates.SaveOperation(pending, _patch, unavailable, true));
        Assert.Single(pending.Pending);
        Assert.Empty(pending.History);
        var reopened = Updates.ReadUpdatesLedger(_ledger);
        var request = Assert.Single(reopened.Pending);
        Assert.Equal(_plan.Stamp, ReviewedFiles.Load(_backup, request.Record.InstallDir, request.Stamp).Stamp);
        var done = Updates.SaveOperation(reopened, request, _ledger, true);
        Assert.Empty(done.Pending);
        Assert.Single(done.History);
        Assert.Throws<IOException>(() => Updates.SaveOperation(done, request, _ledger, true));
        Assert.Single(Updates.ReadUpdatesLedger(_ledger).History);
        Assert.Equal("new", File.ReadAllText(Path.Combine(_game, "b.bin")));
    }

    [Fact]
    public void EveryUndoGetsANewBackupAndARecoverableReceipt()
    {
        var state = Updates.SaveOperation(new(), _patch, _ledger);
        ReviewedFiles.Commit(_plan, _plan.Stamp, _backup);
        state = Updates.SaveOperation(state, _patch, _ledger, true);
        var undo = ReviewedFiles.Reverse(_plan, _backup);
        string shield = _patch.Record.ShieldBackupDir;
        string previous = ReviewedFiles.Attempt(shield, "undo");
        Directory.CreateDirectory(previous);
        Assert.Null(ReviewedFiles.Interrupted(previous, _game, undo.Stamp));
        if (OperatingSystem.IsWindows())
        {
            string failed = ReviewedFiles.Attempt(shield, "undo");
            using var locked = new FileStream(Path.Combine(_game, "a.bin"), FileMode.Open, FileAccess.Read, FileShare.Read);
            Assert.Throws<IOException>(() => ReviewedFiles.Commit(undo, undo.Stamp, failed));
            Assert.Equal("new", File.ReadAllText(Path.Combine(_game, "b.bin")));
            Assert.Null(ReviewedFiles.Interrupted(failed, _game, undo.Stamp));
        }
        string retry = ReviewedFiles.Attempt(shield, "undo");
        Assert.NotEqual(previous, retry);
        var op = new UpdateOperation("undo", "undo", _patch.Record, Path.GetFileName(retry), undo.Stamp);
        state = Updates.SaveOperation(state, op, _ledger);
        ReviewedFiles.Commit(undo, undo.Stamp, retry);
        var restarted = Updates.ReadUpdatesLedger(_ledger);
        var receipt = Assert.Single(restarted.Pending);
        Assert.Equal(undo.Stamp, ReviewedFiles.Load(retry, _game, receipt.Stamp).Stamp);
        var done = Updates.SaveOperation(restarted, receipt, _ledger, true);
        var history = Assert.Single(done.History);
        Assert.Equal(receipt.Attempt, history.UndoAttempt);
        Assert.False(Updates.HasRollback(history));
        Assert.True(Assert.Single(state.History).CanRollback);
        Assert.Equal("old", File.ReadAllText(Path.Combine(_game, "a.bin")));
    }

    [Fact]
    public void IncompleteJournalOnlyReversesAppliedFilesAndGuardsUserEdits()
    {
        ReviewedFiles.Commit(_plan, _plan.Stamp, _backup);
        File.Delete(Path.Combine(_backup, "complete.json"));
        File.WriteAllText(Path.Combine(_game, "a.bin"), "old");
        var repair = Assert.IsType<FileReview>(ReviewedFiles.Interrupted(_backup, _game, _plan.Stamp));
        Assert.Equal("b.bin", Assert.Single(repair.Changes).Relative);
        string file = Path.Combine(_game, "b.bin");
        File.WriteAllText(file, "user edit");
        Assert.Single(ReviewedFiles.Conflicts(repair));
        Assert.Throws<IOException>(() => ReviewedFiles.Commit(repair, repair.Stamp, ReviewedFiles.Attempt(_backup, "repair")));
        Assert.Equal("user edit", File.ReadAllText(file));
        File.WriteAllText(file, "new");
        ReviewedFiles.Commit(repair, repair.Stamp, ReviewedFiles.Attempt(_backup, "repair"));
        Assert.Null(ReviewedFiles.Interrupted(_backup, _game, _plan.Stamp));
    }

    [Fact]
    public void InstallerBlocksAliasesAndNestedTargetsEvenAfterRestart()
    {
        var op = _patch with { Kind = "installer", ProcessId = 1234 };
        Updates.SaveOperation(new(), op, _ledger);
        var state = Updates.ReadUpdatesLedger(_ledger);
        Assert.True(Updates.Reserved(state, Path.Combine(_game.ToUpperInvariant(), ".")));
        Assert.True(Updates.Reserved(state, Path.Combine(_game, "sub")));
        Assert.True(Updates.Reserved(state, _root.FullName));
        Assert.False(Updates.Reserved(state, _game + "-other"));
        Assert.Throws<IOException>(() => Updates.SaveOperation(state, _patch with { Id = "other" }, _ledger));
        var cleared = Updates.SaveOperation(state, op, _ledger, false);
        Assert.False(Updates.Reserved(cleared, _game));
        Assert.Empty(cleared.History);
    }

    [Fact]
    public void OfflineDriveTemporarilyHidesUndoWithoutMutatingHistory()
    {
        ReviewedFiles.Commit(_plan, _plan.Stamp, _backup);
        var record = _patch.Record;
        Directory.Move(_backup, _backup + "-offline");
        Assert.False(Updates.HasRollback(record));
        Assert.True(record.CanRollback);
        Directory.Move(_backup + "-offline", _backup);
        Assert.True(Updates.HasRollback(record));
        record.CanRollback = false;
        Assert.True(Updates.HasRollback(record));
    }

    [Fact]
    public void UnreadableLedgerIsNeverAcceptedAsFresh()
    {
        Assert.Empty(Updates.ReadUpdatesLedger(_ledger).Pending);
        File.WriteAllText(_ledger, "{");
        Assert.ThrowsAny<JsonException>(() => Updates.ReadUpdatesLedger(_ledger));
        Assert.Equal("{", File.ReadAllText(_ledger));
        File.WriteAllText(_ledger, "{}");
        Assert.Throws<InvalidDataException>(() => Updates.ReadUpdatesLedger(_ledger));
        File.WriteAllText(_ledger, "{\"history\":[]}");
        Assert.Empty(Updates.ReadUpdatesLedger(_ledger).Pending);
    }
}
