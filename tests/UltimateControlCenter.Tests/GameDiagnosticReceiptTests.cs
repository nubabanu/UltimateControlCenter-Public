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
