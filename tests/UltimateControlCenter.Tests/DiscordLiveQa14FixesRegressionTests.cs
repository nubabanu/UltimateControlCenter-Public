using System.Text;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

[Collection("PcProfileSerialTests")]
public sealed class DiscordLiveQa14FixesRegressionTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "UltimateControlCenter.csproj")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate ControlCenter repo root.");
    }

    [Fact]
    public void PartyInviteParser_ExtractsCleanInvite_FromDiscordTimestampsBracketsAndDuplicates()
    {
        string discordHeaderPaste = "Guest — gestern um 19:01 Uhr\nucc-party://192.0.2.22:47890/abcd1234abcd1234abc0?nick=Example%20PC";
        Assert.True(FriendsAndPartyService.TryParseInviteUri(discordHeaderPaste, out string host1, out int port1, out string key1, out string nick1));
        Assert.Equal("192.0.2.22", host1);
        Assert.Equal(47890, port1);
        Assert.Equal("abcd1234abcd1234abc0", key1);
        Assert.Equal("Example PC", nick1);

        string duplicateLinesPaste =
            "ucc-party://100.64.0.37:47890/abcd1234abcd1234abc1?nick=Guest\r\n" +
            "ucc-party://100.64.0.37:47890/abcd1234abcd1234abc1?nick=Guest";
        Assert.True(FriendsAndPartyService.TryParseInviteUri(duplicateLinesPaste, out string host2, out int port2, out string key2, out string nick2));
        Assert.Equal("100.64.0.37", host2);
        Assert.Equal(47890, port2);
        Assert.Equal("abcd1234abcd1234abc1", key2);
        Assert.Equal("Guest", nick2);

        string bracketedCloudPaste = "Join here: <ucc-cloud://https%3A%2F%2Fucc.zuhal.dev/rm_f020ecd30ead?token=abcd1234abcd1234abc0&nick=Host>";
        string extracted = FriendsAndPartyService.ExtractCleanInviteToken(bracketedCloudPaste);
        Assert.StartsWith("ucc-cloud://", extracted, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(">", extracted);
    }

    [Fact]
    public void OstGameAndAlbumDerivation_NeverReturnsSteamOrUsername_OnStandardPaths()
    {
        string sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"\\";
        string steamPath = Path.Combine(sysRoot, "Program Files (x86)", "Steam", "steamapps", "common", "Baldur's Gate 3", "Original Soundtrack", "FLAC");
        var (steamGame, steamAlb) = MusicAndQobuzService.DeriveGameAndAlbumNames(steamPath);
        Assert.Equal("Baldur's Gate 3", steamGame);
        Assert.Contains("Original Soundtrack", steamAlb);

        string userMusicPath = Path.Combine(sysRoot, "Users", "Guest", "Music", "Christopher Tin", "Calling All Dawns");
        var (musicArtist, musicAlb) = MusicAndQobuzService.DeriveGameAndAlbumNames(userMusicPath);
        Assert.Equal("Christopher Tin", musicArtist);
        Assert.Equal("Calling All Dawns", musicAlb);
    }

    [Fact]
    public void CloudRelayAesGcmSlot_RoundTripsEncryptedJson_WithRoomKey()
    {
        string roomKey = "abcd1234abcd1234abc0";
        string sampleDigest = "{\"hostNickname\":\"Host\",\"games\":[{\"normKey\":\"eldenring\",\"name\":\"ELDEN RING\",\"isInstalled\":true}]}";
        string cipher = CloudPartyAndSyncService.EncryptPayloadAesGcm(Encoding.UTF8.GetBytes(sampleDigest), roomKey);
        Assert.DoesNotContain("ELDEN RING", cipher);
        byte[] plain = CloudPartyAndSyncService.DecryptPayloadAesGcm(cipher, roomKey);
        Assert.Equal(sampleDigest, Encoding.UTF8.GetString(plain));
    }

    [Fact]
    public void UiRegressionGuards_PreventCastLoopCrushedToolsUpwardHybridAndMusicQueueZeroFallback()
    {
        string repoRoot = FindRepoRoot();

        string filmModal = File.ReadAllText(Path.Combine(repoRoot, "ui-src", "src", "components", "FilmDossierModal.vue"));
        Assert.DoesNotContain("watch(film,", filmModal);
        Assert.Contains("store.filmDossierId", filmModal);

        string topBar = File.ReadAllText(Path.Combine(repoRoot, "ui-src", "src", "components", "TopBar.vue"));
        Assert.Contains("topbar-win-controls", topBar);
        Assert.Contains("sendHostMsg('MINIMIZE_WINDOW')", topBar);

        string aiView = File.ReadAllText(Path.Combine(repoRoot, "ui-src", "src", "views", "AiAssistantView.vue"));
        int stripIdx = aiView.IndexOf("<!-- Control & Model Strip -->", StringComparison.Ordinal);
        int hybridIdx = aiView.IndexOf("<AiHybridVisionAndHfPanel", StringComparison.Ordinal);
        Assert.True(stripIdx > 0 && hybridIdx > stripIdx, "AiHybridVisionAndHfPanel must render below Control & Model Strip so it opens downward.");
        Assert.DoesNotContain("max-height:220px;overflow-y:auto;", aiView);
        Assert.Contains("/api/assistant/tools/execute", aiView);

        string musicView = File.ReadAllText(Path.Combine(repoRoot, "ui-src", "src", "views", "MusicQobuzView.vue"));
        Assert.DoesNotContain("|| queue[0]", musicView);
        Assert.Contains("openMusicItemFolder", musicView);
    }
}
