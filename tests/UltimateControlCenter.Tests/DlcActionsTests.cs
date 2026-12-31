using System.Text.Json;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

[Collection("PcProfileSerialTests")]
public sealed class DlcActionsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("ucc-dlc-test-").FullName;
    private readonly List<string> _sent = [];
    private readonly DlcAndIntegrityService _service;
    public DlcActionsTests()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var meta = new Dictionary<string, CachedSteamDlcMeta>
        {
            ["100"] = new() { AppId = "100", Name = "Free", IsFree = true, CachedAtUnix = now },
            ["101"] = new() { AppId = "101", Name = "Paid", CachedAtUnix = now },
            ["102"] = new() { AppId = "102", Name = "Old", IsFree = true, CachedAtUnix = 1 }
        };
        File.WriteAllText(Path.Combine(_root, "dlc-metadata-cache.json"), JsonSerializer.Serialize(meta));
        _service = new DlcAndIntegrityService(new ProcessRunner(), _root) { DispatchOverride = _sent.Add };
    }
    [Fact]
    public void ReviewedBatchCarriesInstallationAndNeverClaimsInstalled()
    {
        string selected = Path.Combine(_root, "second", "steamapps", "common", "Example");
        string manifest = "\"appid\" \"42\" \"installdir\" \"Example\"";
        Assert.False(DlcAndIntegrityService.MatchesSteamManifest(Path.Combine(_root, "first"), manifest, "42", selected));
        Assert.True(DlcAndIntegrityService.MatchesSteamManifest(Path.Combine(_root, "second"), manifest, "42", selected));
        var entry = new DlcAndIntegrityService.SteamRequest("100", "42", selected);
        var reply = Json(_service.RequestFreeListings([entry]));
        var delivery = reply.GetProperty("results")[0];
        Assert.Equal("42", delivery.GetProperty("Parent").GetString());
        Assert.Equal(selected, delivery.GetProperty("GameDir").GetString());
        Assert.Equal("Requested", delivery.GetProperty("State").GetString());
        Assert.Contains("unverified", delivery.GetProperty("Detail").GetString());
        Assert.False(Ok(Json(_service.CheckDelivery("42","100"))));
    }

    [Fact]
    public void MetadataPagesIncludeListing121()
    {
        var ids = Enumerable.Range(1,121).Select(i=>i.ToString()).ToList();
        Assert.Equal("1", DlcAndIntegrityService.MetadataPage(ids,0,40).First());
        Assert.Equal("41", DlcAndIntegrityService.MetadataPage(ids,40,40).First());
        Assert.Equal("121", Assert.Single(DlcAndIntegrityService.MetadataPage(ids,120,40)));
        Assert.Equal("121", Assert.Single(DlcAndIntegrityService.MetadataPage(ids,120,120)));
    }

    [Fact]
    public void StoreOnlyPolicyBlocksIndividualAndBatchRequests()
    {
        _service.DlcPolicy(true);
        Assert.Equal("Rejected", _service.DispatchDlc("100").State);
        Assert.False(Ok(Json(_service.ClaimAllFreeSteamDlcs(["100"]))));
        Assert.Empty(_sent);
        _service.DlcPolicy(false);
        Assert.Equal("Requested", _service.DispatchDlc("100").State);
    }
    [Fact]
    public void AcceptedStoreNamesAreCaseInsensitive()
    {
        Assert.Equal("Requested", _service.DispatchDlc("100", " steam ").State);
        Assert.Equal("Requested", _service.DispatchDlc("gog-123", "gog", "https://www.gog.com/en/game/demo").State);
        Assert.Equal("Rejected", _service.DispatchDlc("100", "unknown").State);
        Assert.Equal(2, _sent.Count);
    }
    [Fact]
    public void TruncatedChangeRestoresFromPreviousJournalEntry()
    {
        string path = Path.Combine(_root, "addon.esp");
        File.WriteAllText(path, "original pack");
        string? approval = ActionFor("addon.esp", true).GetProperty("token").GetString();
        string id = ActionFor("addon.esp", false, approval).GetProperty("id").GetString()!;
        string record = Path.Combine(_root, "dlc-actions", "change-" + id + ".json");
        Assert.True(File.Exists(record + ".prev"));
        File.WriteAllText(record, "{");
        var plan = Json(_service.UndoDlc(id, true, null));
        Assert.True(Ok(plan));
        Assert.True(Ok(Json(_service.UndoDlc(id, false, plan.GetProperty("token").GetString()))));
        Assert.Equal("original pack", File.ReadAllText(path));
    }
    [Fact]
    public void TruncatedPolicyWillNotRevertToOlderAuthorization()
    {
        _service.DlcPolicy(false);
        _service.DlcPolicy(true);
        File.WriteAllText(Path.Combine(_root, "dlc-actions", "policy.json"), "{");
        Assert.Throws<JsonException>(() => _service.DispatchDlc("100"));
        Assert.Empty(_sent);
    }
    public void Dispose() => Directory.Delete(_root, true);
    private static JsonElement Json(object input) => JsonSerializer.SerializeToElement(input);
    private JsonElement ActionFor(string file, bool preview, string? approved = "") =>
        Json(_service.ToggleInstalledLocalDlcFile("fixture", file, false, _root, preview, approved));
    private static bool Ok(JsonElement item) => item.GetProperty("ok").GetBoolean();
    [Fact]
    public void RequestsAreSeparateFromOwnershipAndCompletion()
    {
        Assert.Equal("Requested", _service.DispatchDlc("100").State);
        Assert.Equal("Rejected", _service.DispatchDlc("101").State);
        var paid = _service.DispatchDlc("101", reported: true);
        Assert.Contains("reported by you", paid.Detail);
        Assert.Contains("unverified", paid.Detail);
        Assert.Equal(new[] { "steam://install/100", "steam://install/101" }, _sent);
    }
    [Theory]
    [InlineData("102")]
    [InlineData("0")]
    [InlineData("103")]
    [InlineData("100/")]
    public void StaleUnknownAndInvalidIdsCannotLaunch(string id)
    {
        Assert.Equal("Rejected", _service.DispatchDlc(id).State);
        Assert.Empty(_sent);
    }
    [Fact]
    public void DispatchFailureHasAnHonestReceipt()
    {
        _service.DispatchOverride = _ => throw new InvalidOperationException();
        Assert.Equal("Failed", _service.DispatchDlc("100").State);
        Assert.Contains("Failed", Json(_service.DlcActivity(2)).ToString());
    }
    [Fact]
    public void BatchReportsPartialFailuresAndRejectsOversize()
    {
        var partial = Json(_service.ClaimAllFreeSteamDlcs(["100","100","101"]));
        Assert.False(Ok(partial));
        Assert.Equal(2, partial.GetProperty("results").GetArrayLength());
        Assert.False(Ok(Json(_service.ClaimAllFreeSteamDlcs(Enumerable.Range(100, 21).Select(i => i.ToString()).ToList()))));
        Assert.Single(_sent);
    }
    [Fact]
    public void GogRequestsOnlyAcceptProductPages()
    {
        Assert.True(DlcAndIntegrityService.GogLink("https://www.gog.com/en/game/a_game"));
        Assert.False(DlcAndIntegrityService.GogLink("https://store.example.org/game/a_game"));
        Assert.False(DlcAndIntegrityService.GogLink("file:///game/test"));
        Assert.False(DlcAndIntegrityService.GogLink("https://www.gog.com/en/game/foo?q=a"));
    }
    [Fact]
    public void PreviewApplyAndRestoreIncludeAllIoStoreFiles()
    {
        foreach (var ext in new[] { ".pak", ".ucas", ".utoc" }) File.WriteAllText(Path.Combine(_root, "extra" + ext), ext);
        var plan = ActionFor("extra.pak", true);
        Assert.True(Ok(plan));
        Assert.Equal(3, plan.GetProperty("files").GetArrayLength());
        Assert.False(Directory.Exists(Path.Combine(_root, "dlc-actions")));
        Assert.False(Ok(ActionFor("extra.pak", false)));
        var result = ActionFor("extra.pak", false, plan.GetProperty("token").GetString());
        Assert.True(Ok(result));
        string id = result.GetProperty("id").GetString()!;
        Assert.True(File.Exists(Path.Combine(_root, "extra.ucas.ucc_disabled")));
        File.Delete(Path.Combine(_root, "extra.ucas.ucc_disabled"));
        var reverse = Json(_service.UndoDlc(id, true, null));
        Assert.True(Ok(reverse));
        string? token = reverse.GetProperty("token").GetString();
        Assert.False(Ok(Json(_service.UndoDlc(id, false, "bad"))));
        Assert.True(Ok(Json(_service.UndoDlc(id, false, token))));
        foreach (var ext in new[] { ".pak", ".ucas", ".utoc" }) Assert.Equal(ext, File.ReadAllText(Path.Combine(_root, "extra" + ext)));
        Assert.False(Ok(Json(_service.UndoDlc(id, false, token))));
    }
    [Fact]
    public void ChangedContentsAndConflictsStopBeforeMutation()
    {
        string path = Path.Combine(_root, "extra.esp");
        File.WriteAllText(path, "before");
        string? token = ActionFor("extra.esp", true).GetProperty("token").GetString();
        File.WriteAllText(path, "edited");
        Assert.False(Ok(ActionFor("extra.esp", false, token)));
        File.WriteAllText(path + ".ucc_disabled", "keep");
        Assert.False(Ok(ActionFor("extra.esp", true)));
        Assert.Equal("keep", File.ReadAllText(path + ".ucc_disabled"));
        Assert.Equal("edited", File.ReadAllText(path));
    }
    [Fact]
    public void RestoreRefusesChangedPackAndRetainsBackup()
    {
        string path = Path.Combine(_root, "optional.esp");
        File.WriteAllText(path, "original");
        var plan = ActionFor("optional.esp", true);
        var result = ActionFor("optional.esp", false, plan.GetProperty("token").GetString());
        string id = result.GetProperty("id").GetString()!;
        File.WriteAllText(path + ".ucc_disabled", "new content");
        var restore = Json(_service.UndoDlc(id, true, null));
        Assert.False(Ok(Json(_service.UndoDlc(id, false, restore.GetProperty("token").GetString()))));
        Assert.Equal("original", File.ReadAllText(Path.Combine(_root, "dlc-actions", id, "0.bak")));
        Assert.Equal("new content", File.ReadAllText(path + ".ucc_disabled"));
    }
}
