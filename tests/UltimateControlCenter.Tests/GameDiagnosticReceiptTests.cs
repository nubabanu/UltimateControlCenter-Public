using System.Text.Json;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class GameDiagnosticReceiptTests
{
    // All reads and writes are synthetic. These tests never open a hardware service.
    private static GameFixHistoryEntry Receipt() => new()
    {
        ActionType="setGpuProfile",Status="applied",VerdictNote="Prior evidence",
        PreviousState=new() {["gpuProfile"]="Quiet",["gpuProfileTarget"]="Tuned"}
    };

    [Fact]
    public void UndoRequiresAnExplicitDistinctPairAndPreservesLegacyNonGpuReceipts()
    {
        var entry=Receipt();
        var json=JsonSerializer.SerializeToElement(entry,UccJson.Web);
        Assert.True(json.GetProperty("undoable").GetBoolean());
        var fields=json.GetProperty("previousState");
        Assert.Equal("Quiet",fields.GetProperty("gpuProfile").GetString());
        Assert.Equal("Tuned",fields.GetProperty("gpuProfileTarget").GetString());
        entry.PreviousState.Remove("gpuProfileTarget");
        Assert.False(entry.Undoable);
        entry.PreviousState=new() {["gpuProfileTarget"]="Stock"};
        Assert.False(entry.Undoable);
        Assert.False(GameAutoDiagnosticsService.HasGpuReceipt(null));
        entry.ActionType="setRtssCap";
        Assert.False(entry.Undoable);
        entry.PreviousState=new(){["rtssId"]="game",["rtssPath"]="game.exe",["rtssStamp"]="revision"};
        Assert.True(entry.Undoable);
        entry.ActionType="applyOptimalOsPreset";
        Assert.True(entry.Undoable);
        entry.Status="reverted";
        Assert.False(entry.Undoable);
    }

    [Theory]
    [InlineData("Unconfirmed","Stock","Unconfirmed")]
    [InlineData("Tuned","","Tuned")]
    [InlineData("Stock","Unknown","Stock")]
    [InlineData("Tuned","Tuned","Tuned")]
    [InlineData("Tuned","Quiet","Stock")]
    [InlineData("Tuned","Quiet","Unconfirmed")]
    public async Task UnknownOrDriftedSelectionsNeverIssueAGpuCommand(string prior,string target,string now)
    {
        var result=await GameAutoDiagnosticsService.SwitchPreferenceAsync(prior,target,()=>now,
            (_,_)=>throw new InvalidOperationException("GPU setter should not be called"));
        Assert.False(result.Ok);
    }

    [Fact]
    public void GuardRechecksTheExpectedSelectionAfterEnteringTheSwitchGate()
    {
        Assert.True(HardwareAndTvService.MatchesGpuPreference(null,"Unconfirmed"));
        Assert.True(HardwareAndTvService.MatchesGpuPreference("Stock","Stock"));
        Assert.False(HardwareAndTvService.MatchesGpuPreference("Unconfirmed","Unconfirmed"));
        Assert.False(HardwareAndTvService.MatchesGpuPreference("Quiet","Tuned"));
        Assert.False(HardwareAndTvService.MatchesGpuPreference("Tuned","Unconfirmed"));
    }

    [Theory]
    [InlineData(-1,"Quiet",false)]
    [InlineData(0,"Tuned",false)]
    [InlineData(0,"Unconfirmed",false)]
    [InlineData(0,"Quiet",true)]
    public async Task UndoRequiresBothAConfirmedResultAndTheRestoredPreference(int code,string after,bool expected)
    {
        var entry=Receipt();
        string current="Tuned";
        var response=await GameAutoDiagnosticsService.SwitchPreferenceAsync(
            entry.PreviousState["gpuProfileTarget"],entry.PreviousState["gpuProfile"],()=>current,
            (desired,expectedCurrent)=>
            {
                Assert.Equal("Quiet",desired);
                Assert.Equal(current,expectedCurrent);
                current=after;
                return Task.FromResult(new ExecResult(code,"",code==0?"":"Driver declined",0));
            });
        int saves=0;
        var outcome=GameAutoDiagnosticsService.CompleteRevert(entry,response,()=>{saves++;return true;});
        Assert.Equal(expected,outcome.Ok);
        Assert.Equal(expected?1:0,saves);
        Assert.Equal(expected?"reverted":"applied",entry.Status);
        if (!expected) Assert.Equal("Prior evidence",entry.VerdictNote);
    }

    [Fact]
    public void MissingFailedAndPartialOptimizerRepliesDoNotResolveHistory()
    {
        var entry=Receipt();
        entry.ActionType="applyOptimalOsPreset";
        foreach (var reply in new object?[]{null,new{},new{ok="true"},new{ok=false,message="No backup."},
            new{ok=true,partial=true},new{ok=true,dryRun=true},new{ok=true,pending=true},new{ok=true,isolatedDryRun=true}})
        {
            var result=GameAutoDiagnosticsService.ConfirmAction(reply);
            var outcome=GameAutoDiagnosticsService.CompleteRevert(entry,result,
                ()=>throw new InvalidOperationException("Failure should not be saved as reverted"));
            Assert.False(outcome.Ok);
            Assert.NotEqual("Restored",outcome.Message);
            Assert.Equal("applied",entry.Status);
        }
        var valid=GameAutoDiagnosticsService.ConfirmAction(new {ok=true,message="Restored exact backup."});
        Assert.True(GameAutoDiagnosticsService.CompleteRevert(entry,valid,()=>true).Ok);
        Assert.Equal("reverted",entry.Status);
        Assert.Contains("Restored exact backup.",entry.VerdictNote);
    }

    [Fact]
    public void VoiceRepliesKeepLocalizedTextAndSeparateTheServiceDetails()
    {
        var saved=MobileRemoteAndVoiceAlertsService.VoiceReceipt(new {ok=true,message="Saved preference."},"Gespeichert","Fehler");
        Assert.Equal((true,"Gespeichert","Saved preference."),saved);
        var refused=MobileRemoteAndVoiceAlertsService.VoiceReceipt(new {ok=false,message="Busy"},"Gespeichert","Fehler");
        Assert.Equal((false,"Fehler","Busy"),refused);
    }

    [Fact]
    public void ReadbackFailureAfterThePowerRequestPreservesRecovery()
    {
        var error=new InvalidOperationException("Power plan unconfirmed");
        var previous=new Dictionary<string,string>();
        foreach (bool started in new[]{false,true})
        {
            var result=GameAutoDiagnosticsService.ConfirmAction(PerformanceDriversService.OptimizationFailure(error,started));
            Assert.False(result.Ok);
            Assert.Equal(started,result.Partial);
            Assert.Equal(started,GameAutoDiagnosticsService.RecordPresetBackup(result,previous));
            Assert.Equal(started,previous.ContainsKey("osOptimizer"));
        }
    }

    [Fact]
    public void RestoreAttemptsIndependentSettingsAndOnlyRemovesACompleteBackup()
    {
        var backup=new PerfOptimizerBackup{AllowAutoGameMode=1,AutoGameModeEnabled=0,AppCaptureEnabled=1};
        var writes=new List<string>();
        bool removed=false;
        var result=GameAutoDiagnosticsService.ConfirmAction(PerformanceDriversService.RestoreOptimizer(backup,
            _=>throw new InvalidOperationException("Plan missing"),(_,name,value)=>{
                writes.Add(name);
                if(name=="AutoGameModeEnabled")throw new IOException("Readback failed");
            },()=>removed=true));
        Assert.False(result.Ok);
        Assert.True(result.Partial);
        Assert.Contains("Plan missing",result.Message);
        Assert.Contains("AutoGameModeEnabled",result.Message);
        Assert.Equal(new[]{"AllowAutoGameMode","AutoGameModeEnabled","AppCaptureEnabled"},writes);
        Assert.False(removed);
        backup.PowerPlanGuid=Guid.NewGuid().ToString();
        var retry=GameAutoDiagnosticsService.ConfirmAction(PerformanceDriversService.RestoreOptimizer(backup,
            _=>{},(_,_,_)=>{},()=>removed=true));
        Assert.True(retry.Ok);
        Assert.True(removed);
    }

    [Fact]
    public void PartialPresetKeepsItsBackupForUndoWithoutClaimingSuccess()
    {
        var entry=new GameFixHistoryEntry{ActionType="applyOptimalOsPreset",Status="partial"};
        var refused=GameAutoDiagnosticsService.ConfirmAction(new {ok=false,message="No backup"});
        Assert.False(GameAutoDiagnosticsService.RecordPresetBackup(refused,entry.PreviousState));
        Assert.Empty(entry.PreviousState);
        var partial=GameAutoDiagnosticsService.ConfirmAction(new {ok=false,partial=true,message="Check mouse."});
        Assert.True(GameAutoDiagnosticsService.RecordPresetBackup(partial,entry.PreviousState));
        Assert.Equal("backup_saved",entry.PreviousState["osOptimizer"]);
        Assert.False(partial.Ok);
        Assert.True(entry.Undoable);
    }

    [Fact]
    public void PartialCleanupReportsIrreversibleProgress()
    {
        var partial=GameAutoDiagnosticsService.ConfirmAction(new {ok=true,deleted=5,skipped=1},true);
        Assert.False(partial.Ok);
        Assert.True(partial.Partial);
        Assert.False(GameAutoDiagnosticsService.ConfirmAction(new {ok=true,deleted=0,skipped=1},true).Partial);
        Assert.False(GameAutoDiagnosticsService.ConfirmAction(new {ok=true,deleted=5,skipped=0},true).Partial);
    }

    [Fact]
    public void AFailedHistoryWriteKeepsTheOriginalReceiptAndReportsPartialSuccess()
    {
        var entry=Receipt();
        var outcome=GameAutoDiagnosticsService.CompleteRevert(entry,new(true,"Restored"),()=>false);
        Assert.False(outcome.Ok);
        Assert.True(outcome.Partial);
        Assert.Equal("applied",entry.Status);
        Assert.Equal("Prior evidence",entry.VerdictNote);
    }
}
