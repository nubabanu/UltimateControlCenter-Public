using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;

namespace UltimateControlCenter.Services;

/// <summary>Read-only inventory. Presence of files is not evidence that a benchmark ran.</summary>
internal static class BenchmarkInventory
{
    private static readonly System.Threading.Lock Sync = new();
    private static object? cached;
    private static long expires;

    // XINPUT_STATE is one packet number followed by a 12-byte XINPUT_GAMEPAD.
    [StructLayout(LayoutKind.Sequential, Size = 16)]
    private struct InputState { }
    [DllImport("xinput1_4.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint XInputGetState(uint index, out InputState state);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GetLogicalProcessorInformationEx(int relationship, [Out] byte[]? buffer, ref uint length);

    private static int? PhysicalCores()
    {
        const int relationProcessorCore = 0;
        uint length = 0;
        GetLogicalProcessorInformationEx(relationProcessorCore, null, ref length);
        if (length is < 8 or > 1048576) return null;
        var buffer = new byte[length];
        if (!GetLogicalProcessorInformationEx(relationProcessorCore, buffer, ref length)) return null;
        int cores = 0;
        for (int offset = 0; offset < length;)
        {
            if (length - offset < 8) return null;
            int size = BitConverter.ToInt32(buffer, offset + 4);
            if (size < 8 || size > length - offset) return null;
            offset += size;
            cores++;
        }
        return cores;
    }

    public static object Hardware()
    {
        lock (Sync)
        {
            if (cached != null && Environment.TickCount64 < expires) return cached;
            var sampledUtc = DateTimeOffset.UtcNow;
            var notes = new List<string>
            {
                "GPU is the detected adapter. Confirm the rendering adapter in game on hybrid PCs.",
                "Audio reports the Windows mix format. Controllers cover active XInput slots only."
            };
            WholePcHardwareBlueprint? rig = null;
            int? cores = null;
            var storage = new List<object>();
            var displays = new List<object>();
            var audio = new List<object>();
            var controllers = new List<object>();
            try
            {
                var gpu = SystemCrashAndSelfDoctorService.ReadLiveGpuDisplayStabilityState().GpuName;
                rig = UniversalPlatformResolver.BuildHardwareOptimalRigBlueprint(gpuNameOverride: gpu);
                cores = PhysicalCores();
            }
            catch { notes.Add("CPU, GPU or memory details unavailable."); }
            try
            {
                foreach (var volume in DriveInfo.GetDrives())
                {
                    if (volume.DriveType != DriveType.Fixed) continue;
                    string drive = volume.Name;
                    try
                    {
                        bool protectedDrive = UniversalPlatformResolver.ShouldSkipSleepingStorage(drive);
                        bool ready = !protectedDrive && volume.IsReady;
                        storage.Add(new
                        {
                            drive, type = "Fixed", protectedDrive,
                            totalGb = ready ? Math.Round(volume.TotalSize / 1073741824d, 1) : (double?)null,
                            freeGb = ready ? Math.Round(volume.AvailableFreeSpace / 1073741824d, 1) : (double?)null
                        });
                    }
                    catch { notes.Add($"Storage details unavailable for {drive}"); }
                }
            }
            catch { notes.Add("Drive list unavailable."); }
            try
            {
                string? primary = System.Windows.Forms.Screen.PrimaryScreen?.DeviceName;
                foreach (var s in CinemaAndSystemService.ConnectedScreens())
                    displays.Add(new { name = s.Name, width = s.Width, height = s.Height, hz = s.Refresh,
                        hdr = s.Hdr, primary = s.WindowsId == primary });
            }
            catch { notes.Add("Display details unavailable."); }
            try
            {
                foreach (var a in CinemaAndSystemService.Outputs())
                    audio.Add(new { name = a.Name, channels = a.Channels, hz = a.Hz, primary = a.Primary, muted = a.Muted });
            }
            catch { notes.Add("Audio details unavailable."); }
            try
            {
                for (uint slot = 0; slot < 4; slot++)
                    if (XInputGetState(slot, out _) == 0) controllers.Add(new { slot = slot + 1, type = "XInput" });
            }
            catch { notes.Add("XInput detection unavailable."); }
            cached = new
            {
                sampledUtc, cpu = rig?.CpuName, gpu = rig?.GpuName, gpuVendor = rig?.GpuVendor,
                ramGb = rig?.TotalRamGb, cores, threads = Environment.ProcessorCount,
                hasBattery = rig?.HasBattery, onBattery = rig?.OnBattery, storage, displays, audio, controllers, notes
            };
            expires = Environment.TickCount64 + 30000;
            return cached;
        }
    }

    private const string UtSource = "https://dri.freedesktop.org/wiki/Benchmarking/";
    private const string FactorioSource = "https://wiki.factorio.com/Command_line_parameters";

    // Keep launch arguments out of catalog data. The caller must separately authorize
    // the selected local game executable. These checks do not establish binary trust.
    private static bool LocalFile(string file, bool executable = false)
    {
        if (string.IsNullOrWhiteSpace(file) || !Path.IsPathFullyQualified(file) || !char.IsAsciiLetter(file[0])
            || file[1] != ':' || file[2] != '\\' || file.AsSpan(2).Contains(':')
            || Path.GetFullPath(file) != file || new DriveInfo(file[..3]).DriveType != DriveType.Fixed
            || UniversalPlatformResolver.ShouldSkipSleepingStorage(file)) return false;
        const FileAttributes blocked = FileAttributes.ReparsePoint | FileAttributes.Offline;
        var info = new FileInfo(file);
        for (var dir = info.Directory; dir != null; dir = dir.Parent)
            if ((dir.Attributes & blocked) != 0) return false;
        if (!info.Exists || (info.Attributes & blocked) != 0 || info.Length == 0) return false;
        if (!executable) return true;
        using var stream = info.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        try
        {
            using var image = new PEReader(stream);
            var headers = image.PEHeaders;
            return headers.PEHeader != null && !headers.IsDll && headers.IsExe;
        }
        catch (BadImageFormatException) { return false; }
    }

    internal static bool TryGetRecipe(string file, out string[] arguments, out string workingDirectory)
    {
        arguments = [];
        workingDirectory = "";
        try
        {
            if (!string.Equals(Path.GetFileName(file), "UT2004.exe", StringComparison.OrdinalIgnoreCase)
                || !LocalFile(file, true)) return false;
            var dir = new FileInfo(file).Directory;
            if (dir?.Parent == null || !dir.Name.Equals("System", StringComparison.OrdinalIgnoreCase)
                || !LocalFile(Path.Combine(dir.FullName, "XGame.u"))
                || !LocalFile(Path.Combine(dir.FullName, "Engine.dll"))
                || !LocalFile(Path.Combine(dir.Parent.FullName, "Maps", "BR-BridgeOfFate.ut2"))) return false;
            arguments = ["br-bridgeoffate?spectatoronly=1?numbots=8?quickstart=1?attractcam=1",
                "-benchmark", "-seconds=60", "-nosound"];
            workingDirectory = dir.FullName;
            return true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        { return false; }
    }

    public static object Inspect(string file)
    {
        static object Route(string kind, bool available, string name, string instructions, string[] restrictions,
            string source = "", string[]? arguments = null, string workingDirectory = "", int durationSeconds = 0)
            => new { kind, available, automated = arguments is { Length: > 0 }, name, instructions, restrictions,
                source, arguments = arguments ?? [], workingDirectory, durationSeconds };

        if (TryGetRecipe(file, out var args, out _))
            return Route("benchmark", true, "Unreal Tournament 2004 · Bridge of Fate",
                "Spectate eight bots offline for 60 benchmark seconds. Review the game benchmark log and frame capture.",
                ["Sound is off. Game logs or settings may be written.", "Installed files checked. This build still needs a measured run."],
                UtSource, args, "System", 60);
        try
        {
            if (LocalFile(file, true))
            {
                var dir = new FileInfo(file).Directory!;
                switch (Path.GetFileName(file).ToLowerInvariant())
                {
                    case "ut2004.exe":
                        return Route("benchmark", false, "Unreal Tournament 2004", "Check the System folder and Bridge of Fate map.",
                            ["Required local benchmark files missing or inaccessible."], UtSource);
                    case "factorio.exe":
                        var root = dir.Parent?.Parent;
                        bool sample = root != null && LocalFile(Path.Combine(root.FullName, "data", "base",
                            "menu-simulations", "menu-simulation-big-defense.zip"));
                        return Route("simulation", sample, "Factorio · simulation timing",
                            "From the game root run bin\\x64\\factorio.exe --benchmark data\\base\\menu-simulations\\menu-simulation-big-defense.zip --benchmark-ticks 1000 --benchmark-runs 1",
                            [sample ? "Local sample found. Confirm save compatibility with this build." : "Bundled sample missing.",
                             "CPU simulation only. Use gameplay for graphics and frame pacing."], FactorioSource);
                    case "sam2.exe":
                        bool demo = dir.Parent != null && LocalFile(Path.Combine(dir.Parent.FullName, "Content", "SeriousSam2", "Demos", "Demo_0001.dem"));
                        return Route("replay", demo, "Serious Sam 2 · recorded demo",
                            "Use the game replay controls for Demo_0001 and capture the same segment twice.",
                            [demo ? "Demo file present. Check version compatibility in game." : "No local Demo_0001 found."]);
                    case "hl2.exe" or "portal2.exe" or "bms.exe" or "cs2.exe" or "hl.exe":
                        return Route("replay", false, "Engine demo candidate", "Check for a locally recorded demo matching the game and build.",
                            ["No compatible recording verified. Use an offline gameplay capture until confirmed."]);
                }
                return Route("gameplay", false, "Gameplay capture", "Compare two captures of the same offline scene, route and settings.",
                    ["No reviewed automatic recipe. Use the normal launcher and avoid multiplayer."]);
            }
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException) { }
        return Route("unavailable", false, "Unavailable", "Check the selected local game executable.",
            ["Missing, protected, linked, inaccessible or unsupported location."]);
    }
}
