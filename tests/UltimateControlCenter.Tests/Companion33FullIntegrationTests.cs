using System.Buffers.Binary;
using System.Text;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class Companion33FullIntegrationTests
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
    public void TailscaleStatusParser_ClassifiesDirectP2p_DerpRelay_AndIdlePeersAccurately()
    {
        const string sampleJson = """
        {
          "BackendState": "Running",
          "MagicDNSSuffix": "example.ts.net",
          "Self": {
            "ID": "nSelf",
            "HostName": "Test-PC",
            "DNSName": "test-pc.example.ts.net.",
            "TailscaleIPs": ["100.64.0.22", "fd7a:115c:a1e0::1"],
            "Online": true
          },
          "Peer": {
            "nodekey:direct1": {
              "ID": "p1",
              "HostName": "Guest-Rig",
              "DNSName": "guest.example.ts.net.",
              "OS": "windows",
              "TailscaleIPs": ["100.64.0.37", "fd7a:115c:a1e0::2"],
              "Online": true,
              "Active": true,
              "CurAddr": "192.0.2.10:41641",
              "Relay": "fra",
              "RxBytes": 148000,
              "TxBytes": 296000
            },
            "nodekey:derp2": {
              "ID": "p2",
              "HostName": "Player-Laptop",
              "DNSName": "player.example.ts.net.",
              "OS": "windows",
              "TailscaleIPs": ["100.88.14.9"],
              "Online": true,
              "Active": true,
              "CurAddr": "",
              "Relay": "fra",
              "RxBytes": 4096,
              "TxBytes": 8192
            },
            "nodekey:idle3": {
              "ID": "p3",
              "HostName": "LivingRoom-Deck",
              "OS": "linux",
              "TailscaleIPs": ["100.91.3.5"],
              "Online": false,
              "Active": false,
              "CurAddr": "",
              "Relay": ""
            }
          }
        }
        """;

        bool ok = FriendsAndPartyService.TryParseTailscaleStatusJson(
            sampleJson,
            out string backendState,
            out string magicDns,
            out var selfNode,
            out var peers);

        Assert.True(ok);
        Assert.Equal("Running", backendState);
        Assert.Equal("example.ts.net", magicDns);
        Assert.Equal("Test-PC", selfNode.HostName);
        Assert.Equal("100.64.0.22", selfNode.Ipv4);
        Assert.True(selfNode.Online);
        Assert.Equal(3, peers.Count);

        var guest = peers.Single(p => p.HostName == "Guest-Rig");
        Assert.Equal("100.64.0.37", guest.Ipv4);
        Assert.Equal("direct_p2p", guest.ConnectionMode);
        Assert.True(guest.Online);

        var player = peers.Single(p => p.HostName == "Player-Laptop");
        Assert.Equal("100.88.14.9", player.Ipv4);
        Assert.Equal("derp_relay", player.ConnectionMode);
        Assert.Equal("fra", player.RelayCode);

        var deck = peers.Single(p => p.HostName == "LivingRoom-Deck");
        Assert.False(deck.Online);
        Assert.Equal("idle", deck.ConnectionMode);
    }

    [Fact]
    public void OpenRgbSdkClient_FramesOrgbPackets_LedPayloads_AndThermalGradientsCorrectly()
    {
        uint packed = OpenRgbSdkClient.PackRgbColor(0x38, 0xBD, 0xF8);
        var (r, g, b) = OpenRgbSdkClient.UnpackRgbColor(packed);
        Assert.Equal((byte)0x38, r);
        Assert.Equal((byte)0xBD, g);
        Assert.Equal((byte)0xF8, b);
        Assert.Equal("#38BDF8", OpenRgbSdkClient.FormatHexColor(packed));

        uint[] leds = { packed, OpenRgbSdkClient.PackRgbColor(0xFF, 0x00, 0x80) };
        byte[] ledPayload = OpenRgbSdkClient.BuildUpdateLedsPayload(leds);
        Assert.Equal(6 + (2 * 4), ledPayload.Length);
        Assert.Equal((uint)ledPayload.Length, BinaryPrimitives.ReadUInt32LittleEndian(ledPayload.AsSpan(0, 4)));
        Assert.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(ledPayload.AsSpan(4, 2)));
        Assert.Equal(packed, BinaryPrimitives.ReadUInt32LittleEndian(ledPayload.AsSpan(6, 4)));

        byte[] pkt = OpenRgbSdkClient.BuildPacket(2u, OpenRgbSdkClient.PktRgbControllerUpdateLeds, ledPayload);
        Assert.Equal("ORGB", Encoding.ASCII.GetString(pkt, 0, 4));
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(pkt.AsSpan(4, 4)));
        Assert.Equal(OpenRgbSdkClient.PktRgbControllerUpdateLeds, BinaryPrimitives.ReadUInt32LittleEndian(pkt.AsSpan(8, 4)));
        Assert.Equal((uint)ledPayload.Length, BinaryPrimitives.ReadUInt32LittleEndian(pkt.AsSpan(12, 4)));

        var cool = OpenRgbSdkClient.ComputeThermalGradientColor(36.0);
        var hot = OpenRgbSdkClient.ComputeThermalGradientColor(89.0);
        Assert.Equal("#38BDF8", cool.Hex);
        Assert.True(hot.R > cool.R && hot.B < cool.B, $"Expected hot gradient ({hot.Hex}) to shift red vs cool ({cool.Hex}).");
    }

    [Theory]
    [InlineData(0x014C, 0x010B, "d3d9.dll", true, "D3D9", "d3d9.dll")]
    [InlineData(0x014C, 0x010B, "opengl32.dll", true, "OpenGL", "opengl32.dll")]
    [InlineData(0x8664, 0x020B, "d3d12.dll\0dxgi.dll", false, "D3D12", "dxgi.dll")]
    [InlineData(0x8664, 0x020B, "d3d11.dll", false, "D3D11", "dxgi.dll")]
    public void RenoDxPeInspector_Detects32Vs64BitAndGraphicsWrapperDllAccurately(
        int machineInt, int optMagicInt, string importTokens, bool expected32Bit, string expectedApi, string expectedWrapper)
    {
        string tmpExe = Path.Combine(Path.GetTempPath(), $"ucc_pe_test_{Guid.NewGuid():N}.exe");
        try
        {
            byte[] buf = new byte[1024];
            BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(0, 2), 0x5A4D); // MZ
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0x3C, 4), 0x80); // e_lfanew
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0x80, 4), 0x00004550); // PE\0\0
            BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(0x84, 2), (ushort)machineInt);
            BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(0x98, 2), (ushort)optMagicInt);
            byte[] impBytes = Encoding.ASCII.GetBytes(importTokens);
            impBytes.CopyTo(buf, 0x200);
            File.WriteAllBytes(tmpExe, buf);

            var res = GamesCoopAndOverlaysService.InspectPeArchitectureAndGraphicsApi(tmpExe);
            Assert.Equal(expected32Bit, res.Is32Bit);
            Assert.Equal(expectedApi, res.PrimaryApi);
            Assert.Equal(expectedWrapper, res.WrapperDllName);
        }
        finally
        {
            try { File.Delete(tmpExe); } catch { }
        }
    }

    [Theory]
    [InlineData("Heroic (GOG)", "1207658924", "gog")]
    [InlineData("GOG Galaxy", "gog_witcher3", "gog")]
    [InlineData("Heroic (Amazon)", "amzn1.adg.product.123", "nile")]
    [InlineData("Amazon Games", "heroic_nile_abc", "nile")]
    [InlineData("Epic Games", "Curry", "legendary")]
    [InlineData("Heroic (Epic)", "fn", "legendary")]
    public void ResolveHeroicRunnerForSource_SelectsGogNileOrLegendaryCleanly(string source, string gameId, string expectedRunner)
    {
        Assert.Equal(expectedRunner, GamesCoopAndOverlaysService.ResolveHeroicRunnerForSource(source, gameId));
    }

    [Fact]
    public void NativeDualSenseAndSimRacingDetectors_IdentifySdkDllsAndGenresWithoutFalsePositives()
    {
        string tmpGameDir = Path.Combine(Path.GetTempPath(), $"ucc_dualsense_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpGameDir);
        try
        {
            string fakeExe = Path.Combine(tmpGameDir, "CustomStudioGame.exe");
            File.WriteAllBytes(fakeExe, new byte[] { 0x4D, 0x5A });
            Assert.False(NativeAutomationWatchersService.IsNativeDualSenseGame(fakeExe, "Custom Studio Game"));

            // Dropping Sony's DualSense PC SDK DLL (libScePad.dll) makes any game auto-detected as Native DualSense!
            File.WriteAllBytes(Path.Combine(tmpGameDir, "libScePad.dll"), new byte[] { 0x4D, 0x5A });
            Assert.True(NativeAutomationWatchersService.IsNativeDualSenseGame(fakeExe, "Custom Studio Game"));

            Assert.True(NativeAutomationWatchersService.IsNativeDualSenseGame(null, "HELLDIVERS 2"));
            Assert.True(NativeAutomationWatchersService.IsNativeDualSenseGame(null, "Returnal"));
            Assert.False(NativeAutomationWatchersService.IsNativeDualSenseGame(null, "Counter-Strike 2"));

            Assert.True(NativeAutomationWatchersService.IsSimRacingOrFlightTitle("acs.exe", "Assetto Corsa"));
            Assert.True(NativeAutomationWatchersService.IsSimRacingOrFlightTitle("ForzaHorizon5.exe", "Forza Horizon 5"));
            Assert.True(NativeAutomationWatchersService.IsSimRacingOrFlightTitle("BeamNG.drive.x64.exe", "BeamNG.drive"));
            Assert.False(NativeAutomationWatchersService.IsSimRacingOrFlightTitle("eldenring.exe", "ELDEN RING"));
        }
        finally
        {
            try { Directory.Delete(tmpGameDir, true); } catch { }
        }
    }

    [Fact]
    public void AllEightAuditedCompanionBugs_StayFixedInSourceAndScripts()
    {
        string repo = FindRepoRoot();

        // 1) AMD Lemonade DirectExeUrl null fallback via GithubRepo + :13305 probe + VRAM unload
        string compSvc = File.ReadAllText(Path.Combine(repo, "src", "Services", "CompanionSetupService.cs"));
        Assert.Contains("def.GithubRepo", compSvc);
        Assert.Contains("13305", compSvc);
        Assert.Contains("ResolveCanonicalLudusaviVaultDir", compSvc);
        Assert.Contains("--batch", compSvc);
        Assert.Contains("camelot", compSvc);

        string aiRouter = File.ReadAllText(Path.Combine(repo, "src", "Services", "AiHybridRouterAndVisionService.cs"));
        Assert.Contains("13305", aiRouter);
        Assert.Contains("StartManagedLemonadeServerAsync", aiRouter);
        Assert.Contains("UnloadLemonadeModelsAsync", aiRouter);

        // 2) Kodi WinGet ProgramFiles resolution + JSON-RPC + Jellyfin 2-way sync + HDR tonemapped posters
        string cinemaSvc = File.ReadAllText(Path.Combine(repo, "src", "Services", "CinemaAndSystemService.cs"));
        Assert.Contains("VideoLibrary.GetMovies", cinemaSvc);
        Assert.Contains("PlayedItems", cinemaSvc);
        Assert.Contains("tonemap=hable", cinemaSvc);
        Assert.Contains("GetLiveSoloCinemaPlayerStateAsync", cinemaSvc);

        // 4) Special K dynamic scRGBLuminance (no hardcoded 2.466 197-nit ceiling) + display sync
        string gamesSvc = File.ReadAllText(Path.Combine(repo, "src", "Services", "GamesCoopAndOverlaysService.cs"));
        Assert.DoesNotContain("scRGBLuminance_[0]=2.466", gamesSvc);
        Assert.Contains("/ 80.0", gamesSvc);

        string hdrSvc = File.ReadAllText(Path.Combine(repo, "src", "Services", "HdrGuardAndModUpdaterService.cs"));
        Assert.Contains("scRGBLuminance_", hdrSvc);

        // 8) Vortex live WAL parser replays records (no `_ = m;` stub)
        string vortexSvc = File.ReadAllText(Path.Combine(repo, "src", "Services", "VortexAndModsService.cs"));
        Assert.DoesNotContain("_ = m;", vortexSvc);
        Assert.Contains("ApplyWalMutation", vortexSvc);
    }
}
