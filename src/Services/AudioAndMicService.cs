using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace UltimateControlCenter.Services;

public sealed partial class AudioAndMicService : IDisposable
{
    private readonly ProcessRunner _runner;
    private static string ApoConfigDir => UniversalPlatformResolver.ResolveEqualizerApoConfigDir();
    private static string ApoVstDir => Path.Combine(UniversalPlatformResolver.ResolveEqualizerApoInstallDir(), "VSTPlugins");
    private static string HrirDir => Path.Combine(ApoConfigDir, @"HeSuVi\hrir");
    private static string OwnerMicTxtPath => Path.Combine(ApoConfigDir, PcProfileManager.Current.ActiveMicEqFile);
    private static string OwnerActiveEqPath => Path.Combine(ApoConfigDir, PcProfileManager.Current.ActiveHeadphoneEqFile);
    private static string UniversalMicTxtPath => Path.Combine(ApoConfigDir, "ucc-mic-dsp.txt");
    private static string UniversalActiveEqPath => Path.Combine(ApoConfigDir, "ucc-headphone-eq.txt");
    private static string HesuviCinPath => Path.Combine(ApoConfigDir, "hesuvi-cinematic.txt");
    private static string NativeHesuviTxtPath => Path.Combine(ApoConfigDir, @"HeSuVi\hesuvi.txt");

    // Preserves owner's MMX 330 Pro files when present; uses universal ucc-*.txt files on friends' PCs!
    private static string MicTxtPath => File.Exists(OwnerMicTxtPath) ? OwnerMicTxtPath : UniversalMicTxtPath;
    private static string ActiveEqPath => File.Exists(OwnerActiveEqPath) ? OwnerActiveEqPath : UniversalActiveEqPath;

    private readonly VoicemeeterRemoteBridge _voicemeeterBridge = new();

    private bool _loopbackRunning;
    private DateTime _lastMultiStreamCheckUtc = DateTime.MinValue;
    private bool _lastMultiStreamActive;
    private bool _realtekDriverAvailable;
    private readonly Lock _multiStreamLock = new();

    // Fast-path caches for 550ms live audio meter polling (avoids slow IPropertyStore RPC, IAudioClient COM activation & disk scans!)
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (int Channels, int Rate, DateTime CachedUtc)> _mixFormatCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Name, DateTime CachedUtc)> _friendlyNameCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, (string Name, string Title, DateTime CachedUtc)> _procTitleCache = new();
    private static readonly PropertyKey PkeyAudioDeviceFormat = new(new Guid("f19f064d-082c-4e27-bc73-6882a1bb8e4c"), 0);
    private List<string?>? _cachedHrirFiles;
    private float? _cachedMicBoostDb;
    private DateTime _lastMicBoostUtc = DateTime.MinValue;
    private object? _cachedAudioApps;
    private DateTime _cachedAudioAppsUtc = DateTime.MinValue;
    private bool _cachedHasOwnerMmxEq;
    private DateTime _lastOwnerEqCheckUtc = DateTime.MinValue;

    private bool HasOwnerMmxEqFast()
    {
        if ((DateTime.UtcNow - _lastOwnerEqCheckUtc).TotalSeconds < 15) return _cachedHasOwnerMmxEq;
        _cachedHasOwnerMmxEq = File.Exists(OwnerMicTxtPath);
        _lastOwnerEqCheckUtc = DateTime.UtcNow;
        return _cachedHasOwnerMmxEq;
    }

    private (int Channels, int Rate) GetFastEndpointFormat(MMDevice dev)
    {
        if (_mixFormatCache.TryGetValue(dev.ID, out var fmt) && (DateTime.UtcNow - fmt.CachedUtc).TotalMinutes < 30)
            return (fmt.Channels, fmt.Rate);

        int ch = 2, rate = 48000;
        bool readOk = false;
        try
        {
            if (dev.Properties.Contains(PkeyAudioDeviceFormat) && dev.Properties[PkeyAudioDeviceFormat].Value is byte[] blob && blob.Length >= 8)
            {
                int c = BitConverter.ToUInt16(blob, 2);
                int r = BitConverter.ToInt32(blob, 4);
                if (c > 0 && r > 0) { ch = c; rate = r; readOk = true; }
            }
        }
        catch { }
        if (!readOk)
        {
            try
            {
                using var ac = dev.CreateAudioClient();
                var mix = ac.MixFormat;
                ch = mix.Channels;
                rate = mix.SampleRate;
            }
            catch { }
        }
        _mixFormatCache[dev.ID] = (ch, rate, DateTime.UtcNow);
        return (ch, rate);
    }

    private string GetCachedFriendlyName(MMDevice dev)
    {
        if (_friendlyNameCache.TryGetValue(dev.ID, out var entry) && (DateTime.UtcNow - entry.CachedUtc).TotalMinutes < 15)
            return entry.Name;
        string name = dev.FriendlyName;
        _friendlyNameCache[dev.ID] = (name, DateTime.UtcNow);
        return name;
    }

    private readonly NativeAutomationWatchersService _watchers;
    private readonly NativeAudioRouterService _router;
    private CinemaAndSystemService? _cinema;
    private AudioAutomationAndRemoteService? _undoSvc;
    private DevicesAndHistoryService? _devices;
    private Action<string>? _jukeboxWebViewDispatcher;
    private Func<bool>? _isUccForegroundGetter;
    private Action<int>? _intentionalSwitchNotifier;

    public void AttachUndoService(AudioAutomationAndRemoteService undoSvc) => _undoSvc = undoSvc;
    public void AttachDevicesService(DevicesAndHistoryService devices) => _devices = devices;

    public void AttachIntentionalSwitchNotifier(Action<int> notifier) => _intentionalSwitchNotifier = notifier;
    public void NotifyIntentionalAudioSwitch(string reason = "", int suppressSec = 12) => _intentionalSwitchNotifier?.Invoke(suppressSec);

    public AudioAndMicService(ProcessRunner runner, NativeAutomationWatchersService watchers, NativeAudioRouterService router)
    {
        _runner = runner;
        _watchers = watchers;
        _router = router;
        _watchers.AttachMediaKeyHandler(HandleGlobalHardwareMediaOrVolumeKey);
    }

    public void AttachKeyboardMediaTargets(
        CinemaAndSystemService cinema,
        Action<string>? jukeboxWebViewDispatcher = null,
        Func<bool>? isUccForegroundGetter = null)
    {
        _cinema = cinema;
        _jukeboxWebViewDispatcher = jukeboxWebViewDispatcher;
        _isUccForegroundGetter = isUccForegroundGetter;
        // Bind CoreAudio default-endpoint volume listener on an MTA ThreadPool thread (never the WinForms STA thread!)
        _ = Task.Run(() => EnsureDefaultVolumeSubscription());
        if (!PcProfileManager.LocalOnly && _watchers.GetKeyboardMediaConfigSnapshot().StartKeyboardHelper)
            _ = Task.Run(EnsureKeyboardDriverHealthyIfConfigured);
    }

    private static string BuildUniqueShortLabel(string devName, string roleLabel, bool hasOwnerMmxEq)
    {
        if (hasOwnerMmxEq)
        {
            if (devName.Contains("Lautsprecher (Realtek", StringComparison.OrdinalIgnoreCase)) return "MMX 330 PRO (Rear)";
            if (devName.Contains("Kopfhörer (Realtek", StringComparison.OrdinalIgnoreCase) || devName.Contains("2nd", StringComparison.OrdinalIgnoreCase)) return "Logitech Speakers (Front)";
            if (devName.Contains("Razer", StringComparison.OrdinalIgnoreCase)) return "Razer USB Headset";
            if (devName.Contains("XG32UCWMG", StringComparison.OrdinalIgnoreCase)) return "ASUS 32\" OLED Audio Out";
            if (devName.Contains("LG TV", StringComparison.OrdinalIgnoreCase) || devName.Contains("SSCR2", StringComparison.OrdinalIgnoreCase)) return "LG OLED TV (HDMI)";
        }
        // Keep the distinguishing driver/device part inside parentheses when Windows uses generic prefixes ("Lautsprecher", "Speakers", "Headphones", "Mikrofon")
        return devName.Length <= 42 ? devName : devName[..41] + "…";
    }

    public object GetFullAudioAndMicState()
    {
        bool realtekMultiStream = EnsureRealtekMultiStreamEnabled(force: false, inspectOnly: true);
        using var enumerator = new MMDeviceEnumerator();
        string defaultRenderId = "";
        string defaultRenderCommsId = "";
        string defaultCaptureId = "";
        string defaultCaptureCommsId = "";
        try { using var dr = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia); defaultRenderId = dr.ID; } catch { }
        try { using var drc = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Communications); defaultRenderCommsId = drc.ID; } catch { }
        try { using var dc = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia); defaultCaptureId = dc.ID; } catch { }
        try { using var dcc = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications); defaultCaptureCommsId = dcc.ID; } catch { }

        bool hasOwnerMmxEq = HasOwnerMmxEqFast();
        bool anyVirtualCable = false;
        string targetRenderCheckId = defaultRenderId;
        bool hasMicTxt = File.Exists(MicTxtPath);
        bool voicemeeterRunning = ActiveProcessSnapshotService.AnyProcessRunning(1200, "voicemeeter", "voicemeeterpro", "voicemeeter8", "voicemeeter8x64");
        int idleVoicemeeterCount = 0;
        var renderSnapForKb = new List<(string Id, string Name, int VolPct, bool Muted)>();
        var rawRender = new List<(int SortOrder, object Item)>();
        foreach (var dev in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            try
            {
                float vol = 0f, peak = 0f;
                bool muted = false;
                int ch = 2, rate = 48000;
                try
                {
                    vol = dev.AudioEndpointVolume.MasterVolumeLevelScalar;
                    muted = dev.AudioEndpointVolume.Mute;
                    peak = dev.AudioMeterInformation.MasterPeakValue;
                    (ch, rate) = GetFastEndpointFormat(dev);
                }
                catch { }

                string devName = GetCachedFriendlyName(dev);
                int volPct = (int)Math.Round(vol * 100);
                renderSnapForKb.Add((dev.ID, devName, volPct, muted));
                if (hasMicTxt && devName.Contains("Lautsprecher (Realtek", StringComparison.OrdinalIgnoreCase))
                    targetRenderCheckId = dev.ID;
                if (!voicemeeterRunning && devName.Contains("Voicemeeter", StringComparison.OrdinalIgnoreCase) && dev.ID != defaultRenderId)
                    idleVoicemeeterCount++;

                bool isLogitech = hasOwnerMmxEq && (devName.Contains("2nd", StringComparison.OrdinalIgnoreCase)
                               || devName.Contains("Kopfhörer (Realtek", StringComparison.OrdinalIgnoreCase)
                               || devName.Contains("Headphones (Realtek", StringComparison.OrdinalIgnoreCase));
                bool isMmx = hasOwnerMmxEq && devName.Contains("Lautsprecher (Realtek", StringComparison.OrdinalIgnoreCase);
                bool isRazer = devName.Contains("Razer", StringComparison.OrdinalIgnoreCase);
                bool isTv = devName.Contains("LG TV", StringComparison.OrdinalIgnoreCase) || devName.Contains("SSCR2", StringComparison.OrdinalIgnoreCase);
                bool isMonitor = devName.Contains("XG32UCWMG", StringComparison.OrdinalIgnoreCase);
                bool isVirtual = NativeAudioRouterService.IsAnyVirtualDeviceName(devName);
                bool isVirtualCable = NativeAudioRouterService.IsVirtualCableDeviceName(devName);
                if (isVirtualCable) anyVirtualCable = true;

                string tvLabel = !string.IsNullOrWhiteSpace(PcProfileManager.Current.LgTvName)
                    ? $"{PcProfileManager.Current.LgTvName} (HDMI Audio)"
                    : "LG OLED TV (HDMI Audio)";

                string roleLabel = isMmx ? "Player 1 Headset (beyerdynamic MMX 330 PRO - Rear Jack)"
                    : isRazer ? (hasOwnerMmxEq ? "Player 2 Headset (Razer USB Sound Card)" : devName)
                    : isLogitech ? "Logitech Desk Speakers (Front Case Green Jack - MultiStream)"
                    : isTv ? tvLabel
                    : isMonitor ? "32\" ASUS OLED Monitor 3.5mm Audio Out (XG32UCWMG)"
                    : isVirtualCable ? $"{devName} (Virtual Cable / Mixer)"
                    : isVirtual ? $"{devName} (Virtual Audio)"
                    : devName;

                string shortLabel = BuildUniqueShortLabel(devName, roleLabel, hasOwnerMmxEq);
                int sortOrder = isMmx ? 1 : isLogitech ? 2 : isRazer ? 3 : isTv ? 4 : isMonitor ? 5 : isVirtualCable ? 7 : isVirtual ? 9 : 6;

                rawRender.Add((sortOrder, new
                {
                    id = dev.ID,
                    name = devName,
                    roleLabel,
                    shortLabel,
                    isLogitech,
                    isVirtual,
                    isVirtualCable,
                    isDefault = dev.ID == defaultRenderId,
                    isDefaultComms = dev.ID == defaultRenderCommsId,
                    volumePct = volPct,
                    muted,
                    peakPct = Math.Round(peak * 100, 1),
                    channels = ch,
                    sampleRate = rate
                }));
            }
            finally { try { dev.Dispose(); } catch { } }
        }
        var renderDevices = rawRender.OrderBy(x => x.SortOrder).Select(x => x.Item).ToList();

        // All active Capture / Microphone devices (also collects activeCapIds & comms mic info in 1 pass!)
        var captureDevices = new List<object>();
        var activeCapIds = new List<string>();
        object? micInfo = null;
        foreach (var cdev in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
        {
            try
            {
                activeCapIds.Add(cdev.ID);
                float cVol = 0f, cPeak = 0f;
                bool cMute = false;
                try
                {
                    cVol = cdev.AudioEndpointVolume.MasterVolumeLevelScalar;
                    cMute = cdev.AudioEndpointVolume.Mute;
                    cPeak = cdev.AudioMeterInformation.MasterPeakValue;
                }
                catch { }
                bool hasOwnerMmxEqCap = hasOwnerMmxEq;
                string cName = GetCachedFriendlyName(cdev);
                if (!voicemeeterRunning && cName.Contains("Voicemeeter", StringComparison.OrdinalIgnoreCase) && cdev.ID != defaultCaptureId)
                    idleVoicemeeterCount++;

                bool cIsVirtual = NativeAudioRouterService.IsAnyVirtualDeviceName(cName);
                bool cIsVirtualCable = NativeAudioRouterService.IsVirtualCableDeviceName(cName);
                if (cIsVirtualCable) anyVirtualCable = true;
                bool cIsFrontPanel = cName.Contains("front panel", StringComparison.OrdinalIgnoreCase)
                                  || cName.Contains("front mic", StringComparison.OrdinalIgnoreCase)
                                  || cName.Contains("vorderseite", StringComparison.OrdinalIgnoreCase);
                bool cIsRealtek = cName.Contains("Realtek", StringComparison.OrdinalIgnoreCase);
                string cRole = (hasOwnerMmxEqCap && cIsRealtek && !cIsFrontPanel) ? "MMX 330 PRO Broadcast Mic (Rear Pink Jack)"
                    : (cIsRealtek && cIsFrontPanel) ? "Front Case Mic Jack (Pink)"
                    : (hasOwnerMmxEqCap && cName.Contains("Razer", StringComparison.OrdinalIgnoreCase)) ? "Player 2 Mic (Razer USB)"
                    : cIsVirtualCable ? $"{cName} (Virtual Cable / Mixer)"
                    : cIsVirtual ? $"{cName} (Virtual Input)"
                    : cName;
                string cShort = (hasOwnerMmxEqCap && cIsRealtek && !cIsFrontPanel) ? "MMX 330 PRO Mic (Rear)"
                    : (cIsRealtek && cIsFrontPanel) ? "Front Panel Mic (Pink)"
                    : (hasOwnerMmxEqCap && cName.Contains("Razer", StringComparison.OrdinalIgnoreCase)) ? "Razer USB Mic"
                    : (cName.Length <= 42 ? cName : cName[..41] + "…");
                int cVolPct = (int)Math.Round(cVol * 100);
                captureDevices.Add(new
                {
                    id = cdev.ID,
                    name = cName,
                    roleLabel = cRole,
                    shortLabel = cShort,
                    isVirtual = cIsVirtual,
                    isVirtualCable = cIsVirtualCable,
                    isDefault = cdev.ID == defaultCaptureId,
                    isDefaultComms = cdev.ID == defaultCaptureCommsId,
                    volumePct = cVolPct,
                    muted = cMute,
                    peakPct = Math.Round(cPeak * 100, 1)
                });

                if (micInfo == null && !string.IsNullOrEmpty(defaultCaptureCommsId) && cdev.ID == defaultCaptureCommsId)
                {
                    double dbfs = cPeak > 0.00001f ? Math.Round(20.0 * Math.Log10(cPeak), 1) : -90.0;
                    float? hwBoostDb;
                    if ((DateTime.UtcNow - _lastMicBoostUtc).TotalSeconds < 30)
                        hwBoostDb = _cachedMicBoostDb;
                    else
                    {
                        hwBoostDb = TryGetOrSetMicHardwareBoostDb(null);
                        _cachedMicBoostDb = hwBoostDb;
                        _lastMicBoostUtc = DateTime.UtcNow;
                    }
                    micInfo = new
                    {
                        id = cdev.ID,
                        name = cName,
                        volumePct = cVolPct,
                        muted = cMute,
                        peakPct = Math.Round(cPeak * 100, 1),
                        dbfs,
                        hardwareBoostDb = hwBoostDb,
                        dsp = ParseMicApoConfig()
                    };
                }
            }
            finally { try { cdev.Dispose(); } catch { } }
        }

        // Native in-process multi-output & input mix router status
        var routerStatus = _router.GetStatusSnapshot();

        // Nucleus Per-Player Audio Config
        string nucIni = Path.Combine(ProcessRunner.GameToolsDir, @"NucleusCoop\Settings.ini");
        string nucP1 = "Default", nucP2 = "Default";
        if (File.Exists(nucIni))
        {
            string raw = File.ReadAllText(nucIni);
            var m1 = Regex.Match(raw, @"(?m)^AudioInstance1=([^\r\n]+)");
            var m2 = Regex.Match(raw, @"(?m)^AudioInstance2=([^\r\n]+)");
            if (m1.Success) nucP1 = m1.Groups[1].Value.Trim();
            if (m2.Success) nucP2 = m2.Groups[1].Value.Trim();
        }

        // Available 52+ HeSuVi HRIR rooms (cached once so 550ms meter poll touches zero disk!)
        _cachedHrirFiles ??= Directory.Exists(HrirDir)
            ? Directory.GetFiles(HrirDir, "*.wav").Select(Path.GetFileName).OrderBy(x => x).ToList()
            : new List<string?>();
        var hrirFiles = _cachedHrirFiles;

        bool hasEqApo = Directory.Exists(ApoConfigDir);
        string apoCfgFile = Path.Combine(ApoConfigDir, "config.txt");
        string apoCfgRaw = hasEqApo && File.Exists(apoCfgFile) ? SafeReadText(apoCfgFile) : "";

        // Read-only, including on desktop. Configuration changes belong to explicit audio actions.
        var hesuviSync = ResolveEffectiveHeSuViStatus(apoCfgRaw);
        string curHrir = hesuviSync.ActiveHrir;
        string hesuviMode = hesuviSync.Mode;

        bool eqApoWiredEq = hasEqApo && Regex.IsMatch(apoCfgRaw, @"(?im)^\s*Include:\s*" + Regex.Escape(Path.GetFileName(ActiveEqPath)));
        bool conflict=hasEqApo && ConvolutionConflict(apoCfgRaw,
            eqApoWiredEq && File.Exists(ActiveEqPath)?SafeReadText(ActiveEqPath):"",
            hesuviSync.NativeIncludedInConfig && File.Exists(NativeHesuviTxtPath)?SafeReadText(NativeHesuviTxtPath):"",
            File.Exists(HesuviCinPath)?SafeReadText(HesuviCinPath):"");
        bool eqApoWiredMic = hasEqApo && Regex.IsMatch(apoCfgRaw, @"(?im)^\s*Include:\s*" + Regex.Escape(Path.GetFileName(MicTxtPath)));
        bool hasRnnoise = File.Exists(Path.Combine(ApoVstDir, "rnnoise_stereo.dll"));
        bool hasHeSuVi = Directory.Exists(HrirDir) && hrirFiles.Count > 0;
        bool virtualCableDetected = anyVirtualCable;

        // Read-only poll: never mutate FxProperties or microphone sample rates inside 550ms status polling!
        bool eqApoHookedRender = hasEqApo && IsEqualizerApoHookedOnDevice("Render", targetRenderCheckId);
        bool eqApoHookedCapture = hasEqApo && IsEqualizerApoHookedOnDevice("Capture", defaultCaptureId);
        int parkedVirtualCount = GetParkedVirtualAudioCount();

        EnsureDefaultVolumeSubscription();

        bool rnnoiseActiveNow = false;
        try
        {
            if (hasMicTxt)
            {
                string rawMic = File.ReadAllText(MicTxtPath);
                rnnoiseActiveNow = Regex.IsMatch(rawMic, @"(?m)^\s*VSTPlugin:\s*Library\s+""rnnoise_stereo\.dll""", RegexOptions.IgnoreCase);
            }
        }
        catch { }
        var discordVoice = InspectDiscordVoiceSettings(eqApoHookedCapture, rnnoiseActiveNow, activeCapIds, forceRefresh: false);
        var realtekJackHealth = InspectRealtekJackHealth(forceRefresh: false);

        return new
        {
            realtekMultiStream,
            realtekDriverAvailable = _realtekDriverAvailable,
            hasEqApo,
            eqApoWiredEq,
            eqApoWiredMic,
            eqApoHookedRender,
            eqApoHookedCapture,
            parkedVirtualCount,
            idleVoicemeeterCount,
            hasRnnoise,
            hasHeSuVi,
            hrirCount = hrirFiles.Count,
            virtualCableDetected,
            policyApiAvailable = TryCheckPolicyApiOnce(),
            renderDevices,
            captureDevices,
            mic = micInfo,
            discordVoice,
            realtekJackHealth,
            router = routerStatus,
            keyboardMedia = GetKeyboardMediaStatus(renderSnapForKb, defaultRenderId, defaultRenderCommsId),
            nucleusAudio = new { player1DeviceId = nucP1, player2DeviceId = nucP2 },
            eq = ParseHeadphoneEqState(),
            hesuvi = new
            {
                mode = hesuviMode,
                activeHrir = curHrir,
                source = hesuviSync.Source,
                nativeHesuviIncluded = hesuviSync.NativeIncludedInConfig,
                doubleConvolutionGuarded = !conflict,
                doubleConvolutionConflict = conflict,
                availableHrirs = hrirFiles
            }
        };
    }

    private static bool? _policyApiAvailCache;
    private static bool TryCheckPolicyApiOnce()
    {
        if (_policyApiAvailCache.HasValue) return _policyApiAvailCache.Value;
        bool ok = TryOpenAudioPolicyFactory(out IntPtr fac, out _, out _, out _);
        ReleaseCom(fac);
        _policyApiAvailCache = ok;
        return ok;
    }

    private static string SafeReadText(string path)
    {
        try { return File.ReadAllText(path); } catch { return ""; }
    }

    // --- NATIVE COM: IPolicyConfig (Instant Default / Voice / Mic Switcher) & Win11 IAudioPolicyConfigFactory (Per-App Router) ---
    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfigNative
    {
        void _0(); void _1(); void _2(); void _3(); void _4(); void _5(); void _6(); void _7(); void _8(); void _9();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
    }

    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
    private class PolicyConfigClientNative { }

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string sourceString, int length, out IntPtr hstring);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out uint length);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetPersistedAppEndpointDel(IntPtr thisPtr, uint pid, int flow, int role, IntPtr deviceIdHString);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetPersistedAppEndpointDel(IntPtr thisPtr, uint pid, int flow, int role, out IntPtr deviceIdHString);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ClearAllPersistedAppEndpointsDel(IntPtr thisPtr);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ComReleaseDel(IntPtr thisPtr);

    private static bool TryOpenAudioPolicyFactory(out IntPtr factory, out int setSlot, out int getSlot, out int clearSlot)
    {
        factory = IntPtr.Zero;
        setSlot = 26; getSlot = 27; clearSlot = 28;
        string cls = "Windows.Media.Internal.AudioPolicyConfig";
        if (WindowsCreateString(cls, cls.Length, out IntPtr hCls) != 0 || hCls == IntPtr.Zero) return false;
        try
        {
            Guid iid21H2 = new("ab3d4648-e242-459f-b02f-541c70306324");
            if (RoGetActivationFactory(hCls, ref iid21H2, out factory) == 0 && factory != IntPtr.Zero)
            {
                setSlot = 26; getSlot = 27; clearSlot = 28;
                return true;
            }
            Guid iidLegacy = new("2a59116d-6c4f-45e0-a74f-707e3fef9258");
            if (RoGetActivationFactory(hCls, ref iidLegacy, out factory) == 0 && factory != IntPtr.Zero)
            {
                setSlot = 25; getSlot = 26; clearSlot = 27;
                return true;
            }
            return false;
        }
        finally { WindowsDeleteString(hCls); }
    }

    private static void ReleaseCom(IntPtr ptr)
    {
        if (ptr == IntPtr.Zero) return;
        IntPtr vtbl = Marshal.ReadIntPtr(ptr);
        var rel = (ComReleaseDel)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vtbl, 2 * IntPtr.Size), typeof(ComReleaseDel));
        rel(ptr);
    }

    private static string ExtractMmDeviceIdFromSwd(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var m = Regex.Match(raw, @"\{[0-9a-fA-F\.]+\}\.\{[0-9a-fA-F\-]+\}");
        return m.Success ? m.Value : "";
    }

    internal NativeAudioRouterService MovieRouter=>_router;

    private void SelectVerifiedDefault(MMDeviceEnumerator en,MMDevice device,int[] roles)
    {
        if(device.State!=DeviceState.Active)throw new IOException("That device is unavailable.");
        string Current(int role)
        {
            using var active=en.GetDefaultAudioEndpoint(device.DataFlow,(Role)role);
            return active.ID;
        }
        var previous=roles.ToDictionary(r=>r,Current);
        var policy=(IPolicyConfigNative)new PolicyConfigClientNative();
        _intentionalSwitchNotifier?.Invoke(6);
        try
        {
            foreach(var role in roles)
                if(!previous[role].Equals(device.ID,StringComparison.OrdinalIgnoreCase))
                    Marshal.ThrowExceptionForHR(policy.SetDefaultEndpoint(device.ID,role));
            if(!roles.All(r=>Current(r).Equals(device.ID,StringComparison.OrdinalIgnoreCase)))
                throw new IOException("Windows did not confirm the requested default device.");
        }
        catch
        {
            foreach(var (role,id) in previous)
                try
                {
                    if(!device.ID.Equals(id,StringComparison.OrdinalIgnoreCase) && Current(role).Equals(device.ID,StringComparison.OrdinalIgnoreCase))
                        policy.SetDefaultEndpoint(id,role);
                }
                catch { }
            throw;
        }
    }

    private void RequireDefault(string deviceId,string scope)
    {
        var result=JsonSerializer.SerializeToElement(SetDefaultAudioDeviceByRole(deviceId,scope));
        if(!result.GetProperty("ok").GetBoolean())throw new IOException(result.GetProperty("message").GetString());
    }

    public object SetDefaultAudioDeviceByRole(string deviceId, string scope = "all")
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            return new { ok = false, message = "Device ID is required." };
        try
        {
            using var en = new MMDeviceEnumerator();
            using var target = en.GetDevice(deviceId);
            int[] roles = scope.ToLowerInvariant() switch
            {
                "multimedia" => new[] { 0, 1 },
                "communications" => new[] { 2 },
                "all" => new[] { 0, 1, 2 },
                _ => throw new ArgumentOutOfRangeException(nameof(scope))
            };
            SelectVerifiedDefault(en,target,roles);
            string friendly=GetCachedFriendlyName(target);
            string lbl = scope.Equals("communications", StringComparison.OrdinalIgnoreCase) ? "Voice / Communications"
                : scope.Equals("multimedia", StringComparison.OrdinalIgnoreCase) ? "Main Media / Games"
                : "Default (All Roles)";
            EnsureDefaultVolumeSubscription(forceRebind: true);
            InvalidateRealtekJackCache();
            try { _devices?.ApplySavedDevicePreferencesIfConfigured(deviceId); } catch { }
            _runner.Log("Audio Default", $"{lbl} -> {friendly}");
            LiveEventBus.Emit(
                category: "hardware_audio_display",
                title: $"Audio Default: {lbl}",
                summary: $"Switched {lbl} to {friendly}",
                severity: "success",
                afterValue: friendly,
                refreshTargets: new[] { "audio", "dashboard" },
                jumpTarget: new LiveEventJumpTarget { Tab = "tab-audio", Label = "Audio Mixer" },
                source: "Audio & Mic");
            return new { ok = true, message = $"Set {lbl} to {friendly}" };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Failed to set default audio device: {ex.Message}" };
        }
    }

    public (bool Ok, string Friendly) SetDefaultByPattern(DataFlow flow, params string[] patterns)
        => SetDefaultByPatternExcluding(null, flow, patterns);

    public (bool Ok, string Friendly) SetDefaultByPatternExcluding(string? excludeSubstring, DataFlow flow, params string[] patterns)
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            var devices = en.EnumerateAudioEndPoints(flow, DeviceState.Active).ToList();
            foreach (var pat in patterns)
            {
                if (string.IsNullOrWhiteSpace(pat)) continue;
                var matches = devices.Where(d =>
                {
                    string nm = GetCachedFriendlyName(d);
                    if (!string.IsNullOrWhiteSpace(excludeSubstring) && nm.Contains(excludeSubstring, StringComparison.OrdinalIgnoreCase))
                        return false;
                    return nm.Contains(pat, StringComparison.OrdinalIgnoreCase);
                }).Take(2).ToArray();
                if (matches.Length==1)
                {
                    var hit=matches[0];
                    SelectVerifiedDefault(en,hit,[0,1,2]);
                    string friendly=GetCachedFriendlyName(hit);
                    EnsureDefaultVolumeSubscription(forceRebind: true);
                    return (true, friendly);
                }
            }
        }
        catch { }
        return (false, "");
    }

    public (bool Ok, bool Muted, string Friendly) ToggleDefaultMicMute()
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            var mic = en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications)
                      ?? en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
            if (mic == null) return (false, false, "");
            bool next = !mic.AudioEndpointVolume.Mute;
            mic.AudioEndpointVolume.Mute = next;
            string name = GetCachedFriendlyName(mic);
            _runner.Log("Mic", $"{(next ? "Muted" : "Unmuted")} {name}");
            return (true, next, name);
        }
        catch { return (false, false, ""); }
    }

    public Task<object> ApplyCustomMultiOutputMatrixAsync(
        string primaryDeviceId,
        List<string> mirrorDeviceIds,
        string? commsDeviceId = null,
        string? micDeviceId = null,
        string? sourceDeviceId = null,
        List<OutputMirrorTargetConfig>? outputTargets = null,
        string? commsMicDeviceId = null,
        bool pauseOnNucleus = true)
    {
        try
        {
            _mixFormatCache.Clear();

            using var en = new MMDeviceEnumerator();
            var activeRender = en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).ToList();

            string primaryName = primaryDeviceId;
            var primaryDev = activeRender.FirstOrDefault(d => d.ID.Equals(primaryDeviceId, StringComparison.OrdinalIgnoreCase));
            bool Missing(string? id) => !string.IsNullOrWhiteSpace(id) && !activeRender.Any(d=>d.ID.Equals(id,StringComparison.OrdinalIgnoreCase));
            if(primaryDev==null || Missing(commsDeviceId) || Missing(sourceDeviceId) ||
                mirrorDeviceIds.Any(Missing) || (outputTargets?.Any(t=>Missing(t.DeviceId))??false))
                return Task.FromResult<object>(new {ok=false,message="A selected playback device is offline. Refresh outputs."});
            if(!string.IsNullOrWhiteSpace(micDeviceId) || !string.IsNullOrWhiteSpace(commsMicDeviceId))
            {
                var recording=en.EnumerateAudioEndPoints(DataFlow.Capture,DeviceState.Active).Select(d=>d.ID).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if(new[]{micDeviceId,commsMicDeviceId}.Any(id=>!string.IsNullOrWhiteSpace(id) && !recording.Contains(id)))
                    return Task.FromResult<object>(new {ok=false,message="A selected microphone is offline. Refresh inputs."});
            }
            if (_router.HasMirror && (mirrorDeviceIds.Count>0 || outputTargets is {Count:>0}))
                return Task.FromResult<object>(new {ok=false,message="Stop the existing mirror before starting another group."});
            if (primaryDev != null)
            {
                primaryName = GetCachedFriendlyName(primaryDev);
                bool separateComms = !string.IsNullOrWhiteSpace(commsDeviceId) && !commsDeviceId.Equals(primaryDeviceId, StringComparison.OrdinalIgnoreCase);
                RequireDefault(primaryDev.ID, separateComms ? "multimedia" : "all");
            }

            if (!string.IsNullOrWhiteSpace(commsDeviceId))
                RequireDefault(commsDeviceId, "communications");

            if (!string.IsNullOrWhiteSpace(micDeviceId))
            {
                bool separateCommsMic = !string.IsNullOrWhiteSpace(commsMicDeviceId) && !commsMicDeviceId.Equals(micDeviceId, StringComparison.OrdinalIgnoreCase);
                RequireDefault(micDeviceId, separateCommsMic ? "multimedia" : "all");
            }
            if (!string.IsNullOrWhiteSpace(commsMicDeviceId))
                RequireDefault(commsMicDeviceId, "communications");

            var targets = outputTargets != null && outputTargets.Count > 0
                ? outputTargets.Where(t => !string.Equals(t.DeviceId, sourceDeviceId ?? primaryDeviceId, StringComparison.OrdinalIgnoreCase)).ToList()
                : mirrorDeviceIds
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Where(id => !string.Equals(id, sourceDeviceId ?? primaryDeviceId, StringComparison.OrdinalIgnoreCase))
                    .Select(id => new OutputMirrorTargetConfig { DeviceId = id, GainPct = 100, Muted = false, DelayMs = 0 })
                    .ToList();

            string? effectiveSource = !string.IsNullOrWhiteSpace(sourceDeviceId) ? sourceDeviceId : primaryDev?.ID;
            var rRes = _router.StartOutputGroup(effectiveSource, targets, pauseOnNucleus);
            if (!rRes.Ok)
            {
                _runner.Log("Custom Audio Matrix", rRes.Message, "", true);
                return Task.FromResult<object>(new { ok = false, message = rRes.Message, errors = rRes.Errors, status = _router.GetStatusSnapshot() });
            }

            string summary = targets.Count > 0
                ? $"Custom Group Active: {rRes.Message}"
                : $"Solo Active: [{primaryName}] (Mirroring OFF)";
            _runner.Log("Custom Audio Matrix", summary);
            return Task.FromResult<object>(new { ok = true, message = summary, targets = rRes.Targets, errors = rRes.Errors, status = _router.GetStatusSnapshot() });
        }
        catch (Exception ex)
        {
            return Task.FromResult<object>(new { ok = false, message = $"Custom matrix failed: {ex.Message}" });
        }
    }

    public object SetNucleusPerPlayerAudio(string player1DeviceId, string player2DeviceId)
    {
        try
        {
            string[] iniPaths =
            {
                Path.Combine(ProcessRunner.GameToolsDir, @"NucleusCoop\Settings.ini"),
                PcProfileManager.Current.ResolveGameSubPath(@"NucleusCoop\Settings.ini")
            };
            int updated = 0;
            foreach (var ini in iniPaths)
            {
                if (!File.Exists(ini)) continue;
                string txt = File.ReadAllText(ini);
                txt = Regex.Replace(txt, @"(?m)^Custom=\d+\r?$", "Custom=1");
                txt = Regex.Replace(txt, @"(?m)^AudioInstance1=[^\r\n]+\r?$", $"AudioInstance1={player1DeviceId}");
                txt = Regex.Replace(txt, @"(?m)^AudioInstance2=[^\r\n]+\r?$", $"AudioInstance2={player2DeviceId}");
                File.WriteAllText(ini, txt, new UTF8Encoding(false));
                updated++;
            }
            _runner.Log("Nucleus Split Audio", $"Updated {updated} Settings.ini files (P1={player1DeviceId}, P2={player2DeviceId})");
            return new { ok = updated > 0, message = updated > 0 ? "Saved custom Player 1 & Player 2 Nucleus Co-Op audio outputs!" : "Nucleus Settings.ini not found." };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Failed saving Nucleus audio: {ex.Message}" };
        }
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<(int Pid, int Flow), string> _appliedRouteCache = new();

    public object GetActiveAudioAppSessions()
    {
        if (_cachedAudioApps != null && (DateTime.UtcNow - _cachedAudioAppsUtc).TotalSeconds < 2.5)
            return _cachedAudioApps;

        var byPid = new Dictionary<int, (string Name, string WindowTitle, string CurrentRenderId, string CurrentRenderName, int VolumePct, bool Muted, double PeakPct, string PersistedRenderId, string PersistedCaptureId)>();
        IntPtr fac = IntPtr.Zero;
        int setSlot = 26, getSlot = 27, clearSlot = 28;
        bool hasPolicy = TryOpenAudioPolicyFactory(out fac, out setSlot, out getSlot, out clearSlot);

        try
        {
            GetPersistedAppEndpointDel? getFn = null;
            if (hasPolicy)
            {
                IntPtr vtbl = Marshal.ReadIntPtr(fac);
                getFn = (GetPersistedAppEndpointDel)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vtbl, getSlot * IntPtr.Size), typeof(GetPersistedAppEndpointDel));
            }

            using var en = new MMDeviceEnumerator();
            string defId = "", defCommsId = "";
            try { defId = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).ID; } catch { }
            try { defCommsId = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Communications).ID; } catch { }

            foreach (var dev in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                string devName = GetCachedFriendlyName(dev);
                // Skip scanning 16+ idle Voicemeeter virtual lanes unless they are Default/Comms or currently carrying audio signal
                if (dev.ID != defId && dev.ID != defCommsId && NativeAudioRouterService.IsAnyVirtualDeviceName(devName))
                {
                    float devPeak = 0f;
                    try { devPeak = dev.AudioMeterInformation.MasterPeakValue; } catch { }
                    if (devPeak < 0.0001f && _appliedRouteCache.IsEmpty) continue;
                }
                try
                {
                    var sessions = dev.AudioSessionManager.Sessions;
                    for (int i = 0; i < sessions.Count; i++)
                    {
                        var s = sessions[i];
                        int pid = (int)s.GetProcessID;
                        if (pid <= 0 || s.IsSystemSoundsSession) continue;

                        float vol = 1f, peak = 0f;
                        bool muted = false;
                        try
                        {
                            vol = s.SimpleAudioVolume.Volume;
                            muted = s.SimpleAudioVolume.Mute;
                            peak = s.AudioMeterInformation.MasterPeakValue;
                        }
                        catch { }

                        string procName;
                        string winTitle;
                        if (_procTitleCache.TryGetValue(pid, out var pEntry) && (DateTime.UtcNow - pEntry.CachedUtc).TotalSeconds < 15)
                        {
                            procName = pEntry.Name;
                            winTitle = pEntry.Title;
                        }
                        else
                        {
                            try
                            {
                                using var pr = System.Diagnostics.Process.GetProcessById(pid);
                                procName = pr.ProcessName;
                                winTitle = pr.MainWindowHandle != IntPtr.Zero ? (pr.MainWindowTitle ?? "") : "";
                                _procTitleCache[pid] = (procName, winTitle, DateTime.UtcNow);
                            }
                            catch { continue; }
                        }

                        if (procName.Equals("UltimateControlCenter", StringComparison.OrdinalIgnoreCase)) continue;

                        string persistedOut = "", persistedIn = "";
                        if (getFn != null)
                        {
                            try
                            {
                                foreach (int r in new[] { 0, 2 })
                                {
                                    if (string.IsNullOrEmpty(persistedOut) && getFn(fac, (uint)pid, 0, r, out IntPtr hsOut) == 0 && hsOut != IntPtr.Zero)
                                    {
                                        string raw = Marshal.PtrToStringUni(WindowsGetStringRawBuffer(hsOut, out uint l1), (int)l1);
                                        WindowsDeleteString(hsOut);
                                        persistedOut = ExtractMmDeviceIdFromSwd(raw);
                                    }
                                    if (string.IsNullOrEmpty(persistedIn) && getFn(fac, (uint)pid, 1, r, out IntPtr hsIn) == 0 && hsIn != IntPtr.Zero)
                                    {
                                        string raw = Marshal.PtrToStringUni(WindowsGetStringRawBuffer(hsIn, out uint l2), (int)l2);
                                        WindowsDeleteString(hsIn);
                                        persistedIn = ExtractMmDeviceIdFromSwd(raw);
                                    }
                                }
                            }
                            catch { }
                        }
                        if (string.IsNullOrEmpty(persistedOut) && _appliedRouteCache.TryGetValue((pid, 0), out var cOut))
                            persistedOut = cOut;
                        if (string.IsNullOrEmpty(persistedIn) && _appliedRouteCache.TryGetValue((pid, 1), out var cIn))
                            persistedIn = cIn;

                        double peakPct = Math.Round(peak * 100.0, 1);
                        if (!byPid.TryGetValue(pid, out var existing) || peakPct > existing.PeakPct)
                        {
                            byPid[pid] = (procName, winTitle, dev.ID, devName, (int)Math.Round(vol * 100), muted, peakPct, persistedOut, persistedIn);
                        }
                    }
                }
                catch { }
            }
        }
        finally
        {
            ReleaseCom(fac);
        }

        var apps = byPid.OrderByDescending(kv => kv.Value.PeakPct).ThenBy(kv => kv.Value.Name, StringComparer.OrdinalIgnoreCase)
            .Select(kv => new
            {
                pid = kv.Key,
                name = kv.Value.Name,
                windowTitle = kv.Value.WindowTitle,
                currentRenderId = kv.Value.CurrentRenderId,
                currentRenderName = kv.Value.CurrentRenderName,
                persistedRenderId = kv.Value.PersistedRenderId,
                persistedCaptureId = kv.Value.PersistedCaptureId,
                volumePct = kv.Value.VolumePct,
                muted = kv.Value.Muted,
                peakPct = kv.Value.PeakPct
            }).ToList();

        var result = new { ok = true, policyApiAvailable = hasPolicy, apps };
        _cachedAudioApps = result;
        _cachedAudioAppsUtc = DateTime.UtcNow;
        return result;
    }

    public object RouteAppAudioEndpoint(int pid, string deviceId, string flow = "render")
    {
        _cachedAudioApps = null;
        if (pid <= 0) return new { ok = false, message = "Invalid process ID." };
        if (!TryOpenAudioPolicyFactory(out IntPtr fac, out int setSlot, out _, out _))
            return new { ok = false, message = "Windows AudioPolicyConfig COM interface unavailable." };

        try
        {
            int flowInt = flow.Equals("capture", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            string ifaceGuid = flowInt == 1 ? "{2eef81be-33fa-4800-9670-1cd474972c3f}" : "{e6327cad-dcec-4949-ae8a-991e976a79d2}";

            // If deviceId is empty/"default", genuinely CLEAR the persisted per-app override by passing IntPtr.Zero!
            string targetId = (deviceId ?? "").Trim();
            bool clearingOverride = string.IsNullOrWhiteSpace(targetId) || targetId.Equals("default", StringComparison.OrdinalIgnoreCase);

            IntPtr hDev = IntPtr.Zero;
            if (!clearingOverride)
            {
                string swd = $@"\\?\SWD#MMDEVAPI#{targetId}#{ifaceGuid}";
                if (WindowsCreateString(swd, swd.Length, out hDev) != 0)
                    return new { ok = false, message = "Failed creating WinRT HSTRING." };
            }

            try
            {
                IntPtr vtbl = Marshal.ReadIntPtr(fac);
                var setFn = (SetPersistedAppEndpointDel)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vtbl, setSlot * IntPtr.Size), typeof(SetPersistedAppEndpointDel));
                int hr0 = setFn(fac, (uint)pid, flowInt, 0, hDev);
                int hr2 = setFn(fac, (uint)pid, flowInt, 2, hDev);
                if (hr0 != 0 && hr2 != 0)
                    return new { ok = false, message = $"Windows rejected per-app route (HR=0x{hr0:X8})." };

                string procLabel = $"PID {pid}";
                try { using var pr = System.Diagnostics.Process.GetProcessById(pid); procLabel = pr.ProcessName; } catch { }
                string dirLbl = flowInt == 1 ? "Mic Input" : "Speaker/Headset Output";

                if (clearingOverride)
                {
                    _appliedRouteCache.TryRemove((pid, flowInt), out _);
                    _runner.Log("Per-App Audio", $"{procLabel} ({dirLbl}) -> Cleared override (System Default)");
                    return new { ok = true, cleared = true, message = $"Cleared {procLabel} {dirLbl} override — now follows Windows System Default!" };
                }

                _appliedRouteCache[(pid, flowInt)] = targetId;
                string friendly = targetId;
                try { using var en = new MMDeviceEnumerator(); friendly = GetCachedFriendlyName(en.GetDevice(targetId)); } catch { }
                _runner.Log("Per-App Audio", $"{procLabel} ({dirLbl}) -> {friendly}");
                return new { ok = true, message = $"Routed {procLabel} {dirLbl} → {friendly}!" };
            }
            finally { if (hDev != IntPtr.Zero) WindowsDeleteString(hDev); }
        }
        finally { ReleaseCom(fac); }
    }

    public object SetAppSessionVolumeOrMute(int pid, int? volumePct, bool? mute)
    {
        _cachedAudioApps = null;
        int updated = 0;
        using var en = new MMDeviceEnumerator();
        foreach (var dev in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            try
            {
                var sessions = dev.AudioSessionManager.Sessions;
                for (int i = 0; i < sessions.Count; i++)
                {
                    var s = sessions[i];
                    if ((int)s.GetProcessID != pid) continue;
                    if (volumePct.HasValue) s.SimpleAudioVolume.Volume = Math.Clamp(volumePct.Value, 0, 100) / 100f;
                    if (mute.HasValue) s.SimpleAudioVolume.Mute = mute.Value;
                    updated++;
                }
            }
            catch { }
        }
        return new { ok = updated > 0, message = updated > 0 ? "Updated app volume." : "App audio session not found." };
    }

    public object ResetAllPerAppAudioRoutes()
    {
        _cachedAudioApps = null;
        if (!TryOpenAudioPolicyFactory(out IntPtr fac, out _, out _, out int clearSlot))
            return new { ok = false, message = "Windows AudioPolicyConfig COM interface unavailable." };
        try
        {
            IntPtr vtbl = Marshal.ReadIntPtr(fac);
            var clrFn = (ClearAllPersistedAppEndpointsDel)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vtbl, clearSlot * IntPtr.Size), typeof(ClearAllPersistedAppEndpointsDel));
            int hr = clrFn(fac);
            if (hr == 0) _appliedRouteCache.Clear();
            _runner.Log("Per-App Audio", $"Reset all per-app audio routes (HR=0x{hr:X8})");
            return new { ok = hr == 0, message = hr == 0 ? "Reset all per-app audio & mic routes back to Windows Default!" : $"Reset returned 0x{hr:X8}." };
        }
        finally { ReleaseCom(fac); }
    }

    public object SetDeviceVolumeOrMute(string deviceId, int? volumePct, bool? mute, bool isCapture = false)
    {
        using var enumerator = new MMDeviceEnumerator();
        var flow = isCapture ? DataFlow.Capture : DataFlow.Render;
        foreach (var d in enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active))
        {
            if (string.Equals(d.ID, deviceId, StringComparison.OrdinalIgnoreCase))
            {
                if (volumePct.HasValue)
                    d.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(volumePct.Value, 0, 100) / 100f;
                if (mute.HasValue)
                    d.AudioEndpointVolume.Mute = mute.Value;
                return new { ok = true, message = $"Updated {d.FriendlyName}" };
            }
        }
        return new { ok = false, message = "Audio device not found." };
    }

    public Task<object> SetAudioMatrixModeAsync(string mode, bool captureUndo = true)
    {
        if (captureUndo)
        {
            try { _undoSvc?.CapturePreSwitchSnapshot($"Audio Matrix -> {mode}"); } catch { }
        }
        _mixFormatCache.Clear();

        try
        {
            using var en = new MMDeviceEnumerator();
            var allActive = en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).ToList();
            var physical = allActive.Where(d => !NativeAudioRouterService.IsAnyVirtualDeviceName(GetCachedFriendlyName(d))).ToList();
            var roles=_cinema?.LoadCinemaUserState().OutputRoles??new CinemaDevices();
            var plan=CinemaAndSystemService.MatchSceneOutputs(roles,CinemaAndSystemService.Outputs(),
                UserCustomizationAndRulesService.DetectIsOwnerRigFast(),PcProfileManager.Current.CouchTvDisplayMatch,PcProfileManager.Current.DeskDisplayMatch);
            MMDevice? Device(AvOutput? selected)=>allActive.FirstOrDefault(d=>d.ID==selected?.Id);
            MMDevice? hp1=Device(plan.Headphones),hp2=Device(plan.SecondHeadphones),spk=Device(plan.Speakers),tv=Device(plan.Tv);
            if(mode=="AllTogether")
            {
                using var current=en.GetDefaultAudioEndpoint(DataFlow.Render,Role.Multimedia);
                hp1=physical.FirstOrDefault(d=>d.ID==current.ID);
            }
            if(mode is not ("SoloSpeakers" or "TvPlusSpeakers") && hp1==null)
                return Task.FromResult<object>(new {ok=false,message="Assign a connected primary headset in Movies → Playback preferences, or choose outputs manually."});
            if(mode is "SoloSpeakers" or "SpeakersPlusHeadphones" or "TvPlusSpeakers" && spk==null)
                return Task.FromResult<object>(new {ok=false,message="Assign a connected room speaker in Movies → Playback preferences."});
            if(_router.HasMirror && mode is not ("SoloHeadphone1" or "SoloSpeakers"))
                return Task.FromResult<object>(new {ok=false,message="Stop the existing mirror first."});

            List<OutputMirrorTargetConfig> ToTargets(params MMDevice?[] devs) => devs
                .Where(d => d != null)
                .Select(d => d!)
                .GroupBy(d => d.ID, StringComparer.OrdinalIgnoreCase)
                .Select(g => new OutputMirrorTargetConfig { DeviceId = g.First().ID, DeviceNameHint = GetCachedFriendlyName(g.First()), GainPct = 100 })
                .ToList();

            void StopForSolo()
            {
                var result=_router.StopOutputGroup();
                if(!result.Ok)throw new InvalidOperationException(result.Message);
            }

            switch (mode)
            {
                case "SoloHeadphone1":
                    StopForSolo();
                    RequireDefault(hp1!.ID, "all");
                    return Task.FromResult<object>(new { ok = true, message = $"Solo Primary Output: {GetCachedFriendlyName(hp1!)} (Mirroring OFF)." });

                case "SoloSpeakers":
                    StopForSolo();
                    RequireDefault(spk!.ID, "all");
                    return Task.FromResult<object>(new { ok = true, message = $"Solo Speakers Output: {GetCachedFriendlyName(spk!)} (Mirroring OFF)." });

                case "DualHeadphonesSame":
                {
                    var second = hp2;
                    if (second == null)
                        return Task.FromResult<object>(new { ok = false, message = "Connect two distinct headphones and assign both in Movies → Playback preferences." });
                    RequireDefault(hp1!.ID, "all");
                    var res = _router.StartOutputGroup(hp1!.ID, ToTargets(second), pauseOnNucleus: true);
                    return Task.FromResult<object>(new { ok = res.Ok, message = res.Message, errors = res.Errors });
                }

                case "DualHeadphonesSplit":
                {
                    var second = hp2;
                    if (second == null)
                        return Task.FromResult<object>(new { ok = false, message = "Connect a second headset/output to configure split audio." });
                    StopForSolo();
                    RequireDefault(hp1!.ID, "all");
                    return Task.FromResult(SetNucleusPerPlayerAudio(hp1!.ID,second.ID));
                }

                case "NucleusDeskAndTv":
                {
                    if (tv == null)
                        return Task.FromResult<object>(new { ok = false, message = "No TV HDMI audio output is active right now — wake the TV or switch display mode to Extended/TV." });
                    StopForSolo();
                    RequireDefault(hp1!.ID, "all");
                    return Task.FromResult(SetNucleusPerPlayerAudio(hp1!.ID,tv.ID));
                }

                case "SpeakersPlusHeadphones":
                {
                    var tgts = ToTargets(spk);
                    if (spk!.ID==hp1!.ID)return Task.FromResult<object>(new {ok=false,message="Choose separate speakers and headphones."});
                    RequireDefault(hp1!.ID, "all");
                    var res = _router.StartOutputGroup(hp1!.ID, tgts, pauseOnNucleus: true);
                    return Task.FromResult<object>(new { ok = res.Ok, message = res.Message, errors = res.Errors });
                }

                case "TvPlusSpeakers":
                {
                    if (tv == null)
                        return Task.FromResult<object>(new { ok = false, message = "No TV HDMI audio device is active right now (TV is off or in single-monitor Desk mode)." });
                    var secondary = spk!;
                    if (secondary.ID==tv.ID)return Task.FromResult<object>(new {ok=false,message="Choose separate TV and room speakers."});
                    RequireDefault(tv.ID, "all");
                    var res = _router.StartOutputGroup(tv.ID, ToTargets(secondary), pauseOnNucleus: true);
                    return Task.FromResult<object>(new { ok = res.Ok, message = res.Message, errors = res.Errors });
                }

                case "AllTogether":
                {
                    var others = physical.Where(d => d.ID != hp1!.ID).ToArray();
                    if (others.Length == 0)
                        return Task.FromResult<object>(new { ok = false, message = "Only 1 physical output device is connected right now." });
                    RequireDefault(hp1!.ID, "all");
                    var res = _router.StartOutputGroup(hp1!.ID, ToTargets(others), pauseOnNucleus: true);
                    return Task.FromResult<object>(new { ok = res.Ok, message = res.Message, errors = res.Errors });
                }

                default:
                    return Task.FromResult<object>(new { ok = false, message = $"Unknown audio matrix mode '{mode}'." });
            }
        }
        catch (Exception ex)
        {
            return Task.FromResult<object>(new { ok = false, message = $"Audio matrix switch failed: {ex.Message}" });
        }
    }

    // Native CoreAudio IPolicyConfig::SetDeviceFormat / SetPropertyValue / SetEndpointVisibility
    [StructLayout(LayoutKind.Sequential)]
    private struct ApoPropertyKey
    {
        public Guid fmtid;
        public uint pid;
        public ApoPropertyKey(string g, uint p) { fmtid = new Guid(g); pid = p; }
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct ApoPropVariant
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr ptrVal;
    }

    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfigFormat
    {
        [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string id, out IntPtr f);
        [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id, int def, out IntPtr f);
        [PreserveSig] int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr endpointFormat, IntPtr mixFormat);
        [PreserveSig] int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string id, int def, out long pm, out long pd);
        [PreserveSig] int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr pm);
        [PreserveSig] int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string id, out int mode);
        [PreserveSig] int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string id, int mode);
        [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string id, int bFxStore, ref ApoPropertyKey key, out ApoPropVariant pv);
        [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string id, int bFxStore, ref ApoPropertyKey key, ref ApoPropVariant pv);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string id, [MarshalAs(UnmanagedType.Bool)] bool visible);
    }

    private DateTime _lastApoHealthCheckUtc = DateTime.MinValue;
    private readonly Lock _apoHealLock = new();
    private static string ParkedVirtualAudioPath => Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "parked-virtual-audio.json");
    private static string ApoFxBackupPath => Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "apo-fxproperties-backup.json");

    private static string ReadFxPropertyStringNative(IPolicyConfigFormat pc, string deviceId, uint pid)
    {
        var pk = new ApoPropertyKey("d04e05a6-594b-4fb6-a80d-01af5eed7d1d", pid);
        if (pc.GetPropertyValue(deviceId, 1, ref pk, out var pv) != 0) return "";
        try
        {
            if (pv.vt == 31 && pv.ptrVal != IntPtr.Zero) // VT_LPWSTR
                return Marshal.PtrToStringUni(pv.ptrVal) ?? "";
            if (pv.vt == (0x1000 | 31) && pv.ptrVal != IntPtr.Zero) // VT_VECTOR | VT_LPWSTR (CALPWSTR: uint cElems + IntPtr pElems)
            {
                // In 64-bit PROPVARIANT, offset 8 is uint cElems, offset 16 is IntPtr pElems; non-zero cElems means CompositeFX array exists
                return "COMPOSITE_VECTOR_PRESENT";
            }
            return "";
        }
        finally
        {
            // Free PropVariant memory safely via ole32 PropVariantClear
            PropVariantClear(ref pv);
        }
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref ApoPropVariant pvar);

    public static bool HasCorruptEmptyCompositeFx(string flowSubKey, string? endpointId)
    {
        if (string.IsNullOrWhiteSpace(endpointId)) return false;
        int idx = endpointId.LastIndexOf('{');
        if (idx < 0) return false;
        string guid = endpointId[idx..];
        try
        {
            using var fx = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                $@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\{flowSubKey}\{guid}\FxProperties",
                Microsoft.Win32.RegistryKeyPermissionCheck.Default,
                System.Security.AccessControl.RegistryRights.QueryValues);
            if (fx == null) return false;
            foreach (var vn in fx.GetValueNames())
            {
                if (!vn.StartsWith("{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (vn.EndsWith(",13", StringComparison.Ordinal) || vn.EndsWith(",14", StringComparison.Ordinal)
                    || vn.EndsWith(",15", StringComparison.Ordinal) || vn.EndsWith(",19", StringComparison.Ordinal)
                    || vn.EndsWith(",20", StringComparison.Ordinal))
                {
                    object? raw = fx.GetValue(vn);
                    string val = raw is string[] arr ? string.Join("", arr) : (raw?.ToString() ?? "");
                    if (string.IsNullOrWhiteSpace(val))
                        return true; // Empty REG_SZ/REG_MULTI_SZ on CompositeFX overrides legacy ,5/,7 with an empty APO chain on Win11!
                }
            }
        }
        catch { }
        return false;
    }

    private static int DeleteCompositeFxRegistryValues(string flowSubKey, string endpointId, bool onlyEmptyStrings)
    {
        int deleted = 0;
        int idx = endpointId.LastIndexOf('{');
        if (idx < 0) return 0;
        string guid = endpointId[idx..];
        try
        {
            using var rk = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                $@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\{flowSubKey}\{guid}\FxProperties",
                Microsoft.Win32.RegistryKeyPermissionCheck.ReadWriteSubTree,
                System.Security.AccessControl.RegistryRights.SetValue | System.Security.AccessControl.RegistryRights.QueryValues);
            if (rk == null) return 0;
            var names = rk.GetValueNames();
            foreach (uint pidNum in new uint[] { 13, 14, 15, 19, 20 })
            {
                string vName = $"{{d04e05a6-594b-4fb6-a80d-01af5eed7d1d}},{pidNum}";
                if (!names.Contains(vName, StringComparer.OrdinalIgnoreCase)) continue;
                if (onlyEmptyStrings)
                {
                    object? raw = rk.GetValue(vName);
                    string val = raw is string[] arr ? string.Join("", arr) : (raw?.ToString() ?? "");
                    if (!string.IsNullOrWhiteSpace(val)) continue;
                }
                rk.DeleteValue(vName, throwOnMissingValue: false);
                deleted++;
            }
        }
        catch { }
        return deleted;
    }

    public static bool IsEqualizerApoHookedOnDevice(string flowSubKey, string? endpointId)
    {
        if (string.IsNullOrWhiteSpace(endpointId)) return false;
        // An empty REG_SZ CompositeFX entry (,13..20) on Windows 11 overrides ,5/,7 with zero APOs!
        if (HasCorruptEmptyCompositeFx(flowSubKey, endpointId))
            return false;

        // 1. Primary path: query CoreAudio IPolicyConfig::GetPropertyValue via Audiosrv RPC
        try
        {
            string fullId = endpointId.StartsWith("{0.0.", StringComparison.Ordinal)
                ? endpointId
                : (flowSubKey.Equals("Capture", StringComparison.OrdinalIgnoreCase) ? "{0.0.1.00000000}." : "{0.0.0.00000000}.") + endpointId[endpointId.LastIndexOf('{')..];
            var pc = (IPolicyConfigFormat)new PolicyConfigClientNative();
            string sfx = ReadFxPropertyStringNative(pc, fullId, 5);
            string mfx = ReadFxPropertyStringNative(pc, fullId, 6);
            string efx = ReadFxPropertyStringNative(pc, fullId, 7);
            string comp13 = ReadFxPropertyStringNative(pc, fullId, 13);
            if (!string.IsNullOrWhiteSpace(comp13) && !comp13.Contains("EACD2258", StringComparison.OrdinalIgnoreCase))
                return false;
            string combined = $"{sfx} {mfx} {efx}";
            if (combined.Contains("EACD2258-FCAC-4FF4-B36D-419E924A6D79", StringComparison.OrdinalIgnoreCase)
                || combined.Contains("EC1CC9CE-FAED-4822-828A-82A81A6F018F", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        catch { }

        // 2. Fallback: open FxProperties with explicit QueryValues-only rights (Users lack EnumerateSubKeys on Win11 FxProperties)
        int idx = endpointId.LastIndexOf('{');
        if (idx < 0) return false;
        string guid = endpointId[idx..];
        try
        {
            using var fx = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                $@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\{flowSubKey}\{guid}\FxProperties",
                Microsoft.Win32.RegistryKeyPermissionCheck.Default,
                System.Security.AccessControl.RegistryRights.QueryValues);
            if (fx == null) return false;
            bool hasApo = false;
            foreach (var vn in fx.GetValueNames())
            {
                object? raw = fx.GetValue(vn);
                string val = raw is string[] arr ? string.Join(" ", arr) : (raw?.ToString() ?? "");
                if (vn.StartsWith("{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},", StringComparison.OrdinalIgnoreCase)
                    && (vn.EndsWith(",13", StringComparison.Ordinal) || vn.EndsWith(",14", StringComparison.Ordinal) || vn.EndsWith(",15", StringComparison.Ordinal)))
                {
                    if (string.IsNullOrWhiteSpace(val))
                        return false;
                    if (!val.Contains("EACD2258", StringComparison.OrdinalIgnoreCase) && !val.Contains("EC1CC9CE", StringComparison.OrdinalIgnoreCase))
                        return false;
                }
                if (val.Contains("EACD2258-FCAC-4FF4-B36D-419E924A6D79", StringComparison.OrdinalIgnoreCase)
                    || val.Contains("EC1CC9CE-FAED-4822-828A-82A81A6F018F", StringComparison.OrdinalIgnoreCase))
                {
                    hasApo = true;
                }
            }
            return hasApo;
        }
        catch { return false; }
    }

    private static int SetFxPropertyStringNative(IPolicyConfigFormat pc, string deviceId, uint pid, string value)
    {
        // Safety Invariant: NEVER pass VT_EMPTY (pv.vt = 0) or empty strings to IPolicyConfig::SetPropertyValue!
        // On Windows 11 24H2, VT_EMPTY writes empty REG_SZ="" entries into CompositeFX (,13..20) that silence Equalizer APO.
        if (string.IsNullOrWhiteSpace(value))
            return -1;
        var pk = new ApoPropertyKey("d04e05a6-594b-4fb6-a80d-01af5eed7d1d", pid);
        var pv = new ApoPropVariant
        {
            vt = 31, // VT_LPWSTR
            ptrVal = Marshal.StringToCoTaskMemUni(value)
        };
        try { return pc.SetPropertyValue(deviceId, 1, ref pk, ref pv); }
        finally { Marshal.FreeCoTaskMem(pv.ptrVal); }
    }

    private static void BackupEndpointFxPropertiesOnce(string flowSubKey, string endpointId)
    {
        try
        {
            int idx = endpointId.LastIndexOf('{');
            if (idx < 0) return;
            string guid = endpointId[idx..];
            using var fx = Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\{flowSubKey}\{guid}\FxProperties");
            if (fx == null) return;
            Dictionary<string, Dictionary<string, object?>> all = new(StringComparer.OrdinalIgnoreCase);
            if (File.Exists(ApoFxBackupPath))
            {
                try { all = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, object?>>>(File.ReadAllText(ApoFxBackupPath)) ?? new(); } catch { }
            }
            string key = $"{flowSubKey}:{guid}";
            if (all.ContainsKey(key)) return;
            var snap = new Dictionary<string, object?>();
            foreach (var vn in fx.GetValueNames()) snap[vn] = fx.GetValue(vn);
            all[key] = snap;
            Directory.CreateDirectory(Path.GetDirectoryName(ApoFxBackupPath)!);
            File.WriteAllText(ApoFxBackupPath, JsonSerializer.Serialize(all, UccJson.Indented), new UTF8Encoding(false));
        }
        catch { }
    }

    public static bool IsTvHdmiAudioName(string? devName)
    {
        if (string.IsNullOrWhiteSpace(devName)) return false;
        return devName.Contains("LG TV", StringComparison.OrdinalIgnoreCase)
            || devName.Contains("SSCR2", StringComparison.OrdinalIgnoreCase)
            || devName.Contains("SONY TV", StringComparison.OrdinalIgnoreCase)
            || devName.Contains("SAMSUNG", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsHdmiOrDisplayAudioName(string? devName)
    {
        if (string.IsNullOrWhiteSpace(devName)) return false;
        return IsTvHdmiAudioName(devName)
            || devName.Contains("AMD High Definition Audio", StringComparison.OrdinalIgnoreCase)
            || devName.Contains("NVIDIA High Definition Audio", StringComparison.OrdinalIgnoreCase)
            || devName.Contains("Intel(R) Display Audio", StringComparison.OrdinalIgnoreCase)
            || devName.Contains("HD Audio Driver for Display Audio", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Non-destructive boot sanitizer safe for ALL PCs (owner rig + shipped portable copies):
    /// 1) Deletes ONLY corrupt empty-string REG_SZ="" CompositeFX (,13..20) artifacts if present and flushes Audiosrv cache.
    /// 2) On single-screen Desk-Only topology (when TV screen is inactive), prevents a standby TV HDMI endpoint from hijacking Default Playback/Comms on the owner rig.
    /// 3) NEVER modifies microphone sample rate, NEVER enables RNNoise VST behind user's back, and NEVER hooks APO onto unconfigured devices on boot.
    /// </summary>
    public void SanitizeBootAudioHealthNonDestructive()
    {
        if (PcProfileManager.PortableIsolatedMode) return;
        lock (_apoHealLock)
        {
            try
            {
                using var en = new MMDeviceEnumerator();
                var pc = (IPolicyConfigFormat)new PolicyConfigClientNative();

                foreach (var (flow, flowName) in new[] { (DataFlow.Render, "Render"), (DataFlow.Capture, "Capture") })
                {
                    foreach (var d in en.EnumerateAudioEndPoints(flow, DeviceState.Active))
                    {
                        if (!HasCorruptEmptyCompositeFx(flowName, d.ID)) continue;
                        int removed = DeleteCompositeFxRegistryValues(flowName, d.ID, onlyEmptyStrings: true);
                        if (removed > 0)
                        {
                            string sfx = ReadFxPropertyStringNative(pc, d.ID, 5);
                            string efx = ReadFxPropertyStringNative(pc, d.ID, 7);
                            if (!string.IsNullOrWhiteSpace(sfx)) SetFxPropertyStringNative(pc, d.ID, 5, sfx);
                            if (!string.IsNullOrWhiteSpace(efx)) SetFxPropertyStringNative(pc, d.ID, 7, efx);
                            _runner.Log("Audio Sanitizer", $"Cleaned {removed} empty CompositeFX override(s) on {GetCachedFriendlyName(d)}");
                        }
                    }
                }

                // Standby TV HDMI Hijack Guard in single-screen Desk-Only mode (verify active monitor is actually Desk, NEVER steal audio when TV-Only mode is active!)
                if (File.Exists(OwnerMicTxtPath) && System.Windows.Forms.Screen.AllScreens.Length == 1
                    && NativeDisplaySwitchHelper.GetActiveDisplayInfo().Mode == "Desk")
                {
                    string defMultiName = "", defCommsName = "";
                    try { defMultiName = GetCachedFriendlyName(en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)); } catch { }
                    try { defCommsName = GetCachedFriendlyName(en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Communications)); } catch { }
                    if (IsTvHdmiAudioName(defMultiName) || IsTvHdmiAudioName(defCommsName))
                    {
                        MMDevice? deskHeadset = en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)
                            .FirstOrDefault(d => GetCachedFriendlyName(d).Contains("Lautsprecher (Realtek", StringComparison.OrdinalIgnoreCase));
                        if (deskHeadset != null)
                        {
                            SetDefaultAudioDeviceByRole(deskHeadset.ID, "all");
                            _runner.Log("Audio Guard", $"Restored Default Playback & Voice from standby TV ({defMultiName}) -> {GetCachedFriendlyName(deskHeadset)}");
                        }
                    }
                }
            }
            catch { }
        }
    }

    public static bool IsMicRnnoiseDoubleGateRisk(out string reason)
    {
        reason = "";
        try
        {
            if (!File.Exists(MicTxtPath)) return false;
            string raw = File.ReadAllText(MicTxtPath);
            bool rnnoiseActive = Regex.IsMatch(raw, @"(?m)^\s*VSTPlugin:\s*Library\s+""rnnoise_stereo\.dll""", RegexOptions.IgnoreCase);
            if (!rnnoiseActive) return false;

            double preamp = 0.0;
            var mp = Regex.Match(raw, @"(?m)^Preamp:\s*(-?\d+(?:\.\d+)?)\s*dB", RegexOptions.IgnoreCase);
            if (mp.Success) double.TryParse(mp.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out preamp);
            float? boost = TryGetOrSetMicHardwareBoostDb(null);

            if (preamp < 0.0 || (boost.HasValue && boost.Value <= 10.0f))
            {
                reason = $"Equalizer APO 'rnnoise_stereo.dll' is active with Preamp {preamp:+0.0;-0.0;0.0} dB and Mic Boost +{(boost ?? 0f):0} dB — this starves RNNoise VAD below -60 dBFS and fights Discord Krisp noise suppression.";
                return true;
            }
        }
        catch { }
        return false;
    }

    public object RepairDiscordMicGainAndBypassDoubleGate()
    {
        if (PcProfileManager.PortableIsolatedMode)
            return new { ok = true, message = "Skipped in isolated test mode." };
        var notes = new List<string>();
        try
        {
            using var en = new MMDeviceEnumerator();
            MMDevice? mic = null;
            try { mic = en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications); } catch { }
            mic ??= en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).FirstOrDefault();
            if (mic != null)
            {
                if (mic.AudioEndpointVolume.Mute)
                {
                    mic.AudioEndpointVolume.Mute = false;
                    notes.Add($"Unmuted {GetCachedFriendlyName(mic)}");
                }
                if (mic.AudioEndpointVolume.MasterVolumeLevelScalar < 0.90f)
                {
                    mic.AudioEndpointVolume.MasterVolumeLevelScalar = 1.0f;
                    notes.Add("Set Mic Level -> 100%");
                }
            }

            float? curBoost = TryGetOrSetMicHardwareBoostDb(null);
            if (curBoost.HasValue && curBoost.Value < 20.0f)
            {
                float? applied = TryGetOrSetMicHardwareBoostDb(20.0f);
                _cachedMicBoostDb = applied;
                _lastMicBoostUtc = DateTime.UtcNow;
                notes.Add($"Raised Analog Mic Boost +{curBoost.Value:0} dB -> +{(applied ?? 20f):0} dB");
            }

            if (File.Exists(MicTxtPath))
            {
                string raw = File.ReadAllText(MicTxtPath);
                bool rnnoiseActive = Regex.IsMatch(raw, @"(?m)^\s*VSTPlugin:\s*Library\s+""rnnoise_stereo\.dll""", RegexOptions.IgnoreCase);
                if (rnnoiseActive)
                {
                    UpdateMicDspConfig(rnnoiseEnabled: false, preampDb: 3.0, highPassEnabled: true, highPassHz: 85, mudCutDb: -1.5, presenceDb: 2.0, hardwareBoostDb: null);
                    notes.Add("Bypassed double-gating Equalizer APO RNNoise VST (+3.0 dB clean broadcast EQ)");
                }
            }

            // If Discord is installed, not currently running, and stuck on experimental/legacy audioSubsystem, safely normalize it to "standard" without interrupting calls!
            var dv = InspectDiscordVoiceSettings(
                eqApoHookedCapture: Directory.Exists(ApoConfigDir),
                rnnoiseEnabled: false,
                activeCaptureIds: null,
                forceRefresh: true);
            if (dv.Installed && !dv.IsRunning && !dv.AudioSubsystem.Equals("standard", StringComparison.OrdinalIgnoreCase) && File.Exists(dv.SettingsPath))
            {
                var patched = PatchDiscordSettingsFileToStandard(dv.SettingsPath);
                if (patched.Ok)
                {
                    InvalidateDiscordVoiceCache();
                    notes.Add($"Switched Discord audioSubsystem '{patched.PreviousSubsystem}' -> 'standard' (backup saved)");
                }
            }

            string summary = notes.Count > 0
                ? string.Join(" • ", notes)
                : "Microphone is unmuted at 100% with clean gain staging and zero double-gating.";
            _runner.Log("Mic Doctor", summary);
            return new { ok = true, actions = notes, message = summary };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Microphone repair failed: {ex.Message}" };
        }
    }

    // =========================================================================
    // DISCORD VOICE ENGINE & APO COMPATIBILITY INSPECTOR + 1-CLICK SAFE FIXER
    // =========================================================================
    public sealed class DiscordMediaEngineSnapshot
    {
        public bool Parsed { get; set; }
        public string InputDeviceId { get; set; } = "default";
        public double InputVolume { get; set; } = 100;
        public bool Mute { get; set; }
        public bool Deaf { get; set; }
        public string Mode { get; set; } = "VOICE_ACTIVITY";
        public string ActiveInputProfile { get; set; } = "";
        public bool BypassSystemInputProcessing { get; set; }
        public bool NoiseCancellation { get; set; }
        public bool NoiseSuppression { get; set; }
        public bool AutomaticGainControl { get; set; }
        public bool EchoCancellation { get; set; }
        public bool AutoThreshold { get; set; } = true;
        public double ThresholdDb { get; set; } = -60;
        public bool AutomaticAudioSubsystem { get; set; }
    }

    public sealed class DiscordVoiceIssue
    {
        public string Id { get; set; } = "";
        public string Severity { get; set; } = "warn"; // warn | fail
        public string Title { get; set; } = "";
        public string Detail { get; set; } = "";
        public string FixAction { get; set; } = "";
        public string FixLabel { get; set; } = "";
    }

    public sealed class DiscordVoiceDiagnostics
    {
        public bool Installed { get; set; }
        public bool IsRunning { get; set; }
        public string ClientName { get; set; } = "Discord";
        public string SettingsPath { get; set; } = "";
        public string AudioSubsystem { get; set; } = "standard";
        public DiscordMediaEngineSnapshot MediaEngine { get; set; } = new();
        public string Status { get; set; } = "pass"; // pass | warn | fail | info
        public string Summary { get; set; } = "";
        public string PrimaryFixAction { get; set; } = "";
        public string PrimaryFixLabel { get; set; } = "";
        public List<DiscordVoiceIssue> Issues { get; set; } = new();
    }

    private readonly Lock _discordDiagLock = new();
    private DiscordVoiceDiagnostics? _cachedDiscordDiag;
    private DateTime _lastDiscordDiagUtc = DateTime.MinValue;

    public void InvalidateDiscordVoiceCache()
    {
        lock (_discordDiagLock)
        {
            _cachedDiscordDiag = null;
            _lastDiscordDiagUtc = DateTime.MinValue;
        }
    }

    public static byte[]? SnappyDecompress(ReadOnlySpan<byte> src)
    {
        try
        {
            int pos = 0;
            if (!TryReadVarint64(src, ref pos, out ulong uncompLen) || uncompLen > 16 * 1024 * 1024)
                return null;
            var dst = new byte[(int)uncompLen];
            int outPos = 0;
            while (pos < src.Length)
            {
                byte tag = src[pos++];
                int tagType = tag & 0x03;
                if (tagType == 0)
                {
                    int lenCode = tag >> 2;
                    int litLen;
                    if (lenCode < 60)
                    {
                        litLen = lenCode + 1;
                    }
                    else
                    {
                        int extraBytes = lenCode - 59;
                        if (pos + extraBytes > src.Length) return null;
                        int v = 0;
                        for (int b = 0; b < extraBytes; b++) v |= src[pos++] << (8 * b);
                        litLen = v + 1;
                    }
                    if (pos + litLen > src.Length || outPos + litLen > dst.Length) return null;
                    src.Slice(pos, litLen).CopyTo(dst.AsSpan(outPos, litLen));
                    pos += litLen;
                    outPos += litLen;
                }
                else
                {
                    int copyLen, offset;
                    if (tagType == 1)
                    {
                        if (pos >= src.Length) return null;
                        copyLen = ((tag >> 2) & 0x07) + 4;
                        offset = ((tag & 0xE0) << 3) | src[pos++];
                    }
                    else if (tagType == 2)
                    {
                        if (pos + 2 > src.Length) return null;
                        copyLen = (tag >> 2) + 1;
                        offset = src[pos] | (src[pos + 1] << 8);
                        pos += 2;
                    }
                    else
                    {
                        if (pos + 4 > src.Length) return null;
                        copyLen = (tag >> 2) + 1;
                        offset = src[pos] | (src[pos + 1] << 8) | (src[pos + 2] << 16) | (src[pos + 3] << 24);
                        pos += 4;
                    }
                    if (offset <= 0 || offset > outPos || outPos + copyLen > dst.Length) return null;
                    for (int k = 0; k < copyLen; k++)
                    {
                        dst[outPos] = dst[outPos - offset];
                        outPos++;
                    }
                }
            }
            return outPos == dst.Length ? dst : dst[..outPos];
        }
        catch { return null; }
    }

    private static bool TryReadVarint64(ReadOnlySpan<byte> buf, ref int pos, out ulong value)
    {
        value = 0;
        int shift = 0;
        while (pos < buf.Length && shift < 64)
        {
            byte b = buf[pos++];
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return true;
            shift += 7;
        }
        return false;
    }

    private static void WriteVarint64(Stream dst, ulong value)
    {
        while (value >= 0x80)
        {
            dst.WriteByte((byte)((value & 0x7F) | 0x80));
            value >>= 7;
        }
        dst.WriteByte((byte)value);
    }

    public static uint ComputeLevelDbMaskedCrc32C(byte recordType, ReadOnlySpan<byte> payload)
    {
        uint crc = 0xFFFFFFFFu;
        crc = System.Numerics.BitOperations.Crc32C(crc, recordType);
        int i = 0;
        while (i + 8 <= payload.Length)
        {
            ulong q = BitConverter.ToUInt64(payload.Slice(i, 8));
            crc = System.Numerics.BitOperations.Crc32C(crc, q);
            i += 8;
        }
        while (i < payload.Length)
        {
            crc = System.Numerics.BitOperations.Crc32C(crc, payload[i]);
            i++;
        }
        crc ^= 0xFFFFFFFFu;
        return (((crc >> 15) | (crc << 17)) + 0xA282EAD8u);
    }

    public static byte[] BuildLevelDbWalWriteBatchPayload(ulong sequenceNumber, ReadOnlySpan<byte> userKey, ReadOnlySpan<byte> value)
    {
        using var ms = new MemoryStream(24 + userKey.Length + value.Length);
        Span<byte> hdr = stackalloc byte[12];
        BitConverter.TryWriteBytes(hdr[..8], sequenceNumber);
        BitConverter.TryWriteBytes(hdr.Slice(8, 4), 1u); // count = 1
        ms.Write(hdr);
        ms.WriteByte(1); // kTypeValue = 1
        WriteVarint64(ms, (ulong)userKey.Length);
        ms.Write(userKey);
        WriteVarint64(ms, (ulong)value.Length);
        ms.Write(value);
        return ms.ToArray();
    }

    public static void AppendLevelDbWalRecord(Stream logStream, ReadOnlySpan<byte> batchPayload)
    {
        const int BlockSize = 32768;
        const int HeaderSize = 7;

        logStream.Seek(0, SeekOrigin.End);
        int offset = 0;
        bool isFirst = true;
        int remainingPayload = batchPayload.Length;
        Span<byte> recHdr = stackalloc byte[HeaderSize];

        do
        {
            int blockOffset = (int)(logStream.Position % BlockSize);
            int leftover = BlockSize - blockOffset;
            if (leftover < HeaderSize)
            {
                if (leftover > 0)
                    logStream.Write(new byte[leftover]);
                leftover = BlockSize;
            }

            int avail = leftover - HeaderSize;
            int fragLen = Math.Min(remainingPayload, avail);
            bool isLast = (remainingPayload - fragLen) == 0;
            byte recType = (isFirst && isLast) ? (byte)1 // FULL
                         : isFirst ? (byte)2             // FIRST
                         : isLast ? (byte)4              // LAST
                         : (byte)3;                      // MIDDLE

            var chunk = batchPayload.Slice(offset, fragLen);
            uint maskedCrc = ComputeLevelDbMaskedCrc32C(recType, chunk);

            BitConverter.TryWriteBytes(recHdr[..4], maskedCrc);
            BitConverter.TryWriteBytes(recHdr.Slice(4, 2), (ushort)fragLen);
            recHdr[6] = recType;

            logStream.Write(recHdr);
            logStream.Write(chunk);

            offset += fragLen;
            remainingPayload -= fragLen;
            isFirst = false;
        }
        while (remainingPayload > 0);
    }

    public static (bool Found, byte[] RawKey, byte[] RawValue, ulong RecordSeq, ulong GlobalMaxSeq, string ActiveLogPath, string ExtractedJson)
        TryReadLatestDiscordMediaEngineRecord(string ldbDir)
    {
        byte[] bestKey = Array.Empty<byte>();
        byte[] bestVal = Array.Empty<byte>();
        ulong bestSeq = 0;
        bool hasBest = false;
        ulong globalMaxSeq = 1;
        ulong manifestLogNum = 0;

        if (string.IsNullOrWhiteSpace(ldbDir) || !Directory.Exists(ldbDir))
            return (false, bestKey, bestVal, 0, 0, "", "");

        static IEnumerable<byte[]> ReadWalLogicalRecords(ReadOnlySpan<byte> raw)
        {
            var results = new List<byte[]>();
            int pos = 0;
            using var accum = new MemoryStream();
            bool inFrag = false;
            while (pos + 7 <= raw.Length)
            {
                int blkRem = 32768 - (pos % 32768);
                if (blkRem < 7) { pos += blkRem; continue; }
                ushort rlen = BitConverter.ToUInt16(raw.Slice(pos + 4, 2));
                byte rtype = raw[pos + 6];
                if (rtype == 0 || pos + 7 + rlen > raw.Length) break;
                var slice = raw.Slice(pos + 7, rlen);
                pos += 7 + rlen;

                if (rtype == 1) // FULL
                {
                    accum.SetLength(0);
                    inFrag = false;
                    results.Add(slice.ToArray());
                }
                else if (rtype == 2) // FIRST
                {
                    accum.SetLength(0);
                    accum.Write(slice);
                    inFrag = true;
                }
                else if (rtype == 3 && inFrag) // MIDDLE
                {
                    accum.Write(slice);
                }
                else if (rtype == 4 && inFrag) // LAST
                {
                    accum.Write(slice);
                    inFrag = false;
                    results.Add(accum.ToArray());
                    accum.SetLength(0);
                }
            }
            return results;
        }

        // 1. Inspect MANIFEST-* for LastSequence (tag 4) and LogNumber (tag 2)
        try
        {
            foreach (var mf in Directory.EnumerateFiles(ldbDir, "MANIFEST-*").OrderByDescending(File.GetLastWriteTimeUtc).Take(2))
            {
                using var fs = new FileStream(mf, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (fs.Length is < 7 or > 16 * 1024 * 1024) continue;
                byte[] buf = new byte[fs.Length];
                int read = fs.Read(buf, 0, buf.Length);
                foreach (var rec in ReadWalLogicalRecords(buf.AsSpan(0, read)))
                {
                    int p = 0;
                    var sp = rec.AsSpan();
                    while (p < sp.Length && TryReadVarint64(sp, ref p, out ulong tag))
                    {
                        if (tag == 1) // Comparator
                        {
                            if (!TryReadVarint64(sp, ref p, out ulong slen) || p + (int)slen > sp.Length) break;
                            p += (int)slen;
                        }
                        else if (tag == 2) // LogNumber
                        {
                            if (!TryReadVarint64(sp, ref p, out ulong ln)) break;
                            if (ln > manifestLogNum) manifestLogNum = ln;
                        }
                        else if (tag == 3 || tag == 9) // NextFileNumber / PrevLogNumber
                        {
                            if (!TryReadVarint64(sp, ref p, out _)) break;
                        }
                        else if (tag == 4) // LastSequence
                        {
                            if (!TryReadVarint64(sp, ref p, out ulong ls)) break;
                            if (ls > globalMaxSeq) globalMaxSeq = ls;
                        }
                        else
                        {
                            break;
                        }
                    }
                }
            }
        }
        catch { }

        // 2. Scan all .log WAL files for WriteBatches
        string newestLogPath = "";
        try
        {
            var logFiles = Directory.EnumerateFiles(ldbDir, "*.log").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
            if (manifestLogNum > 0)
            {
                string expected = Path.Combine(ldbDir, $"{manifestLogNum:D6}.log");
                if (File.Exists(expected)) newestLogPath = expected;
            }
            if (string.IsNullOrEmpty(newestLogPath) && logFiles.Count > 0)
                newestLogPath = logFiles[^1];

            foreach (var lf in logFiles)
            {
                using var fs = new FileStream(lf, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (fs.Length is < 7 or > 16 * 1024 * 1024) continue;
                byte[] buf = new byte[fs.Length];
                int read = fs.Read(buf, 0, buf.Length);
                foreach (var batch in ReadWalLogicalRecords(buf.AsSpan(0, read)))
                {
                    if (batch.Length < 12) continue;
                    ulong seq = BitConverter.ToUInt64(batch, 0);
                    uint cnt = BitConverter.ToUInt32(batch, 8);
                    ulong endSeq = seq + (cnt > 0 ? cnt - 1UL : 0UL);
                    if (endSeq > globalMaxSeq) globalMaxSeq = endSeq;

                    int p = 12;
                    var sp = batch.AsSpan();
                    for (uint itemIdx = 0; itemIdx < cnt && p < sp.Length; itemIdx++)
                    {
                        byte vtype = sp[p++];
                        if (!TryReadVarint64(sp, ref p, out ulong klen) || p + (int)klen > sp.Length) break;
                        var kSpan = sp.Slice(p, (int)klen);
                        p += (int)klen;
                        ReadOnlySpan<byte> vSpan = ReadOnlySpan<byte>.Empty;
                        if (vtype == 1)
                        {
                            if (!TryReadVarint64(sp, ref p, out ulong vlen) || p + (int)vlen > sp.Length) break;
                            vSpan = sp.Slice(p, (int)vlen);
                            p += (int)vlen;
                        }
                        ulong itemSeq = seq + itemIdx;
                        if (klen >= 20
                            && Encoding.ASCII.GetString(kSpan).EndsWith("MediaEngineStore", StringComparison.Ordinal)
                            && Encoding.ASCII.GetString(kSpan).Contains("discord.com", StringComparison.OrdinalIgnoreCase))
                        {
                            if (!hasBest || itemSeq >= bestSeq)
                            {
                                hasBest = vtype == 1 && vSpan.Length > 2;
                                bestSeq = itemSeq;
                                bestKey = kSpan.ToArray();
                                bestVal = vSpan.ToArray();
                            }
                        }
                    }
                }
            }
        }
        catch { }

        // 3. Scan .ldb SSTables for prefix-compressed entries with 8-byte internal key trailer (seq << 8 | vtype)
        try
        {
            foreach (var tf in Directory.EnumerateFiles(ldbDir, "*.ldb").OrderByDescending(File.GetLastWriteTimeUtc).Take(16))
            {
                using var fs = new FileStream(tf, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (fs.Length is < 48 or > 16 * 1024 * 1024) continue;
                byte[] raw = new byte[fs.Length];
                int read = fs.Read(raw, 0, raw.Length);
                var span = raw.AsSpan(0, read);
                if (BitConverter.ToUInt64(span.Slice(span.Length - 8, 8)) != 0xDB4775248B80FB57UL) continue;

                int fPos = span.Length - 48;
                if (!TryReadVarint64(span, ref fPos, out _) || !TryReadVarint64(span, ref fPos, out _)
                    || !TryReadVarint64(span, ref fPos, out ulong idxOff) || !TryReadVarint64(span, ref fPos, out ulong idxSz))
                    continue;

                static byte[]? ReadBlock(ReadOnlySpan<byte> table, ulong off, ulong sz)
                {
                    if (off > (ulong)table.Length || sz > (ulong)table.Length || off + sz + 1 > (ulong)table.Length)
                        return null;
                    var sl = table.Slice((int)off, (int)sz);
                    return table[(int)(off + sz)] == 1 ? SnappyDecompress(sl) : sl.ToArray();
                }

                var idxBlock = ReadBlock(span, idxOff, idxSz);
                if (idxBlock == null || idxBlock.Length < 8) continue;
                uint numRestarts = BitConverter.ToUInt32(idxBlock, idxBlock.Length - 4);
                long entriesEnd = idxBlock.Length - 4L - (long)numRestarts * 4L;
                if (entriesEnd <= 0 || entriesEnd > idxBlock.Length) continue;

                int ip = 0;
                var idxSpan = idxBlock.AsSpan();
                while (ip < entriesEnd)
                {
                    if (!TryReadVarint64(idxSpan, ref ip, out _)
                        || !TryReadVarint64(idxSpan, ref ip, out ulong nonShared)
                        || !TryReadVarint64(idxSpan, ref ip, out ulong valLen))
                        break;
                    ip += (int)nonShared;
                    if (ip + (int)valLen > entriesEnd) break;
                    int vp = ip;
                    ip += (int)valLen;
                    if (!TryReadVarint64(idxSpan, ref vp, out ulong blkOff) || !TryReadVarint64(idxSpan, ref vp, out ulong blkSz))
                        continue;

                    var dblk = ReadBlock(span, blkOff, blkSz);
                    if (dblk == null || dblk.Length < 12) continue;
                    string fastAscii = Encoding.ASCII.GetString(dblk);
                    if (!fastAscii.Contains("MediaEngineStore", StringComparison.Ordinal)) continue;

                    uint dRestarts = BitConverter.ToUInt32(dblk, dblk.Length - 4);
                    long dEnd = dblk.Length - 4L - (long)dRestarts * 4L;
                    if (dEnd <= 0 || dEnd > dblk.Length) continue;

                    int dp = 0;
                    byte[] prevKey = Array.Empty<byte>();
                    var dSpan = dblk.AsSpan();
                    while (dp < dEnd)
                    {
                        if (!TryReadVarint64(dSpan, ref dp, out ulong kShared)
                            || !TryReadVarint64(dSpan, ref dp, out ulong kNonShared)
                            || !TryReadVarint64(dSpan, ref dp, out ulong dValLen))
                            break;
                        if ((int)kShared > prevKey.Length || dp + (int)kNonShared + (int)dValLen > dEnd) break;

                        byte[] curKey = new byte[(int)kShared + (int)kNonShared];
                        if (kShared > 0) Buffer.BlockCopy(prevKey, 0, curKey, 0, (int)kShared);
                        dSpan.Slice(dp, (int)kNonShared).CopyTo(curKey.AsSpan((int)kShared));
                        dp += (int)kNonShared;
                        var vSpan = dSpan.Slice(dp, (int)dValLen);
                        dp += (int)dValLen;
                        prevKey = curKey;

                        if (curKey.Length <= 8) continue;
                        ulong packed = BitConverter.ToUInt64(curKey, curKey.Length - 8);
                        ulong seq = packed >> 8;
                        byte vtype = (byte)(packed & 0xFF);
                        if (seq > globalMaxSeq) globalMaxSeq = seq;

                        var userKeySpan = curKey.AsSpan(0, curKey.Length - 8);
                        string ukStr = Encoding.ASCII.GetString(userKeySpan);
                        if (ukStr.EndsWith("MediaEngineStore", StringComparison.Ordinal)
                            && ukStr.Contains("discord.com", StringComparison.OrdinalIgnoreCase)
                            && !ukStr.Contains("discordapp.com", StringComparison.OrdinalIgnoreCase))
                        {
                            if (!hasBest || seq > bestSeq)
                            {
                                hasBest = vtype == 1 && vSpan.Length > 2;
                                bestSeq = seq;
                                bestKey = userKeySpan.ToArray();
                                bestVal = vSpan.ToArray();
                            }
                        }
                    }
                }
            }
        }
        catch { }

        string extractedJson = "";
        if (hasBest && bestVal.Length > 1)
        {
            extractedJson = bestVal[0] switch
            {
                0x00 => Encoding.Unicode.GetString(bestVal, 1, bestVal.Length - 1),
                0x01 => Encoding.UTF8.GetString(bestVal, 1, bestVal.Length - 1),
                (byte)'{' => Encoding.UTF8.GetString(bestVal),
                _ => Encoding.UTF8.GetString(bestVal, 1, bestVal.Length - 1)
            };
        }

        return (hasBest && !string.IsNullOrWhiteSpace(extractedJson), bestKey, bestVal, bestSeq, globalMaxSeq, newestLogPath, extractedJson);
    }

    public static (bool Ok, string PreviousProfile, string UpdatedJson, string Error) PatchDiscordMediaEngineBypassJson(string existingJson)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(existingJson))
                return (false, "", existingJson, "Empty MediaEngineStore JSON.");

            var root = JsonNode.Parse(existingJson)?.AsObject();
            if (root == null)
                return (false, "", existingJson, "MediaEngineStore root is not a JSON object.");

            string prevProfile = "";
            bool changed = false;

            void PatchProfileNode(JsonObject obj)
            {
                if (obj.ContainsKey("bypassSystemInputProcessing") || obj.ContainsKey("activeInputProfile") || obj.ContainsKey("inputDeviceId"))
                {
                    string prof = obj["activeInputProfile"]?.GetValue<string>() ?? "";
                    if (string.IsNullOrEmpty(prevProfile) && !string.IsNullOrEmpty(prof))
                        prevProfile = prof;

                    obj["bypassSystemInputProcessing"] = false;
                    if (!string.IsNullOrWhiteSpace(prof) && !prof.Equals("CUSTOM", StringComparison.OrdinalIgnoreCase))
                        obj["activeInputProfile"] = "CUSTOM";
                    changed = true;
                }
            }

            PatchProfileNode(root);
            foreach (var kv in root.ToList())
            {
                if (kv.Value is JsonObject childObj)
                    PatchProfileNode(childObj);
            }

            if (!changed)
            {
                if (root["default"] is not JsonObject defObj)
                {
                    defObj = new JsonObject();
                    root["default"] = defObj;
                }
                defObj["bypassSystemInputProcessing"] = false;
                defObj["activeInputProfile"] = "CUSTOM";
            }

            string updated = root.ToJsonString();
            return (true, string.IsNullOrEmpty(prevProfile) ? "STUDIO" : prevProfile, updated, "");
        }
        catch (Exception ex)
        {
            return (false, "", existingJson, ex.Message);
        }
    }

    public static string? TryExtractDiscordMediaEngineText(ReadOnlySpan<byte> raw, bool isLdb)
    {
        // Fast path: uncompressed .log WAL or uncompressed .ldb
        string rawText = Encoding.UTF8.GetString(raw);
        if (rawText.Contains("\"inputDeviceId\"", StringComparison.Ordinal))
            return rawText;
        if (!isLdb || raw.Length < 48) return null;

        // LevelDB SSTable footer magic (last 8 bytes little-endian): 0xdb4775248b80fb57
        ulong magic = BitConverter.ToUInt64(raw.Slice(raw.Length - 8, 8));
        if (magic != 0xDB4775248B80FB57UL) return null;

        int fPos = raw.Length - 48;
        if (!TryReadVarint64(raw, ref fPos, out _) || !TryReadVarint64(raw, ref fPos, out _)
            || !TryReadVarint64(raw, ref fPos, out ulong idxOff) || !TryReadVarint64(raw, ref fPos, out ulong idxSz))
            return null;

        static byte[]? ReadLevelDbBlock(ReadOnlySpan<byte> table, ulong off, ulong sz)
        {
            if (off > (ulong)table.Length || sz > (ulong)table.Length || off + sz + 1 > (ulong)table.Length)
                return null;
            var slice = table.Slice((int)off, (int)sz);
            byte compType = table[(int)(off + sz)];
            return compType == 1 ? SnappyDecompress(slice) : slice.ToArray();
        }

        var idxBlock = ReadLevelDbBlock(raw, idxOff, idxSz);
        if (idxBlock == null || idxBlock.Length < 8) return null;

        uint numRestarts = BitConverter.ToUInt32(idxBlock, idxBlock.Length - 4);
        long entriesEnd = idxBlock.Length - 4L - (long)numRestarts * 4L;
        if (entriesEnd <= 0 || entriesEnd > idxBlock.Length) return null;

        int p = 0;
        var idxSpan = idxBlock.AsSpan();
        while (p < entriesEnd)
        {
            if (!TryReadVarint64(idxSpan, ref p, out _)
                || !TryReadVarint64(idxSpan, ref p, out ulong nonShared)
                || !TryReadVarint64(idxSpan, ref p, out ulong valLen))
                break;
            p += (int)nonShared;
            if (p + (int)valLen > entriesEnd) break;
            int vPos = p;
            if (TryReadVarint64(idxSpan, ref vPos, out ulong blkOff) && TryReadVarint64(idxSpan, ref vPos, out ulong blkSz))
            {
                var dblk = ReadLevelDbBlock(raw, blkOff, blkSz);
                if (dblk != null)
                {
                    string txt = Encoding.UTF8.GetString(dblk);
                    if (txt.Contains("\"inputDeviceId\"", StringComparison.Ordinal))
                        return txt;
                }
            }
            p += (int)valLen;
        }
        return null;
    }

    public static DiscordMediaEngineSnapshot ParseDiscordMediaEngineSnapshot(string rawText)
    {
        var snap = new DiscordMediaEngineSnapshot();
        if (string.IsNullOrWhiteSpace(rawText)) return snap;

        // Find the latest MediaEngineStore JSON fragment containing "inputDeviceId"
        int keyIdx = rawText.LastIndexOf("\"inputDeviceId\"", StringComparison.Ordinal);
        if (keyIdx < 0) return snap;

        int winStart = Math.Max(0, keyIdx - 1400);
        int winEnd = Math.Min(rawText.Length, keyIdx + 2400);
        string slice = rawText[winStart..winEnd];
        snap.Parsed = true;

        string ReadStr(string prop, string def = "")
        {
            var m = Regex.Match(slice, $"\"{Regex.Escape(prop)}\"\\s*:\\s*\"([^\"]*)\"");
            return m.Success ? m.Groups[1].Value : def;
        }
        bool ReadBool(string prop, bool def = false)
        {
            var m = Regex.Match(slice, $"\"{Regex.Escape(prop)}\"\\s*:\\s*(true|false)");
            return m.Success ? m.Groups[1].Value.Equals("true", StringComparison.OrdinalIgnoreCase) : def;
        }
        double ReadNum(string prop, double def = 0)
        {
            var m = Regex.Match(slice, $"\"{Regex.Escape(prop)}\"\\s*:\\s*(-?\\d+(?:\\.\\d+)?)");
            return m.Success && double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) ? v : def;
        }

        snap.InputDeviceId = ReadStr("inputDeviceId", "default");
        snap.InputVolume = Math.Round(ReadNum("inputVolume", 100), 1);
        snap.Mute = ReadBool("mute", false);
        snap.Deaf = ReadBool("deaf", false);
        snap.Mode = ReadStr("mode", "VOICE_ACTIVITY");
        snap.ActiveInputProfile = ReadStr("activeInputProfile", "");
        snap.BypassSystemInputProcessing = ReadBool("bypassSystemInputProcessing", false);
        snap.NoiseCancellation = ReadBool("noiseCancellation", false);
        snap.NoiseSuppression = ReadBool("noiseSuppression", false);
        snap.AutomaticGainControl = ReadBool("automaticGainControl", false);
        snap.EchoCancellation = ReadBool("echoCancellation", false);
        snap.AutoThreshold = ReadBool("autoThreshold", true);
        snap.ThresholdDb = ReadNum("threshold", -60);
        snap.AutomaticAudioSubsystem = ReadBool("automaticAudioSubsystem", false);
        return snap;
    }

    public static (bool Ok, string PreviousSubsystem, string UpdatedJson, string Error) PatchDiscordAudioSubsystemJson(string existingJson, string targetSubsystem = "standard")
    {
        try
        {
            JsonObject root = string.IsNullOrWhiteSpace(existingJson)
                ? new JsonObject()
                : (JsonNode.Parse(existingJson)?.AsObject() ?? new JsonObject());
            string prev = root["audioSubsystem"]?.GetValue<string>() ?? "default";
            root["audioSubsystem"] = targetSubsystem;
            string updated = root.ToJsonString(UccJson.Indented);
            return (true, prev, updated, "");
        }
        catch (Exception ex)
        {
            return (false, "", existingJson, ex.Message);
        }
    }

    public static (bool Ok, string PreviousSubsystem, string BackupPath, string Error) PatchDiscordSettingsFileToStandard(string settingsPath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(settingsPath) || !File.Exists(settingsPath))
                return (false, "", "", "Discord settings.json not found.");
            string orig = File.ReadAllText(settingsPath, Encoding.UTF8);
            var (ok, prev, updated, err) = PatchDiscordAudioSubsystemJson(orig, "standard");
            if (!ok) return (false, prev, "", err);

            string bak = settingsPath + ".ucc.bak";
            if (!File.Exists(bak))
                File.WriteAllText(bak, orig, new UTF8Encoding(false));

            string tmp = settingsPath + ".ucc.tmp";
            File.WriteAllText(tmp, updated, new UTF8Encoding(false));
            File.Move(tmp, settingsPath, overwrite: true);
            return (true, prev, bak, "");
        }
        catch (Exception ex)
        {
            return (false, "", "", ex.Message);
        }
    }

    public static DiscordVoiceDiagnostics EvaluateDiscordVoiceHealth(
        bool installed,
        bool isRunning,
        string clientName,
        string settingsPath,
        string audioSubsystem,
        DiscordMediaEngineSnapshot media,
        bool eqApoHookedCapture,
        bool rnnoiseEnabled,
        IReadOnlyCollection<string>? activeCaptureIds)
    {
        var diag = new DiscordVoiceDiagnostics
        {
            Installed = installed,
            IsRunning = isRunning,
            ClientName = clientName,
            SettingsPath = settingsPath,
            AudioSubsystem = string.IsNullOrWhiteSpace(audioSubsystem) ? "standard" : audioSubsystem.Trim(),
            MediaEngine = media
        };

        if (!installed)
        {
            diag.Status = "info";
            diag.Summary = "Discord not installed on this PC.";
            return diag;
        }

        string subLow = diag.AudioSubsystem.ToLowerInvariant();
        bool managedByDiscordAuto = media.Parsed && media.AutomaticAudioSubsystem;
        if (subLow is "experimental" or "legacy" && !managedByDiscordAuto)
        {
            diag.Issues.Add(new DiscordVoiceIssue
            {
                Id = "discord_audio_subsystem",
                Severity = "warn",
                Title = $"{clientName} Audio Subsystem Is Pinned to '{diag.AudioSubsystem}'",
                Detail = $"Discord's '{diag.AudioSubsystem}' subsystem can occasionally drop Realtek/USB mics until you leave and rejoin voice. Switch to 'standard' for rock-solid voice capture.",
                FixAction = "fix_discord_audio_subsystem",
                FixLabel = "1-Click Switch Discord to Standard Subsystem"
            });
        }

        if (media.Parsed)
        {
            if (media.BypassSystemInputProcessing && eqApoHookedCapture)
            {
                string profileHint = !string.IsNullOrWhiteSpace(media.ActiveInputProfile)
                    && !media.ActiveInputProfile.Equals("CUSTOM", StringComparison.OrdinalIgnoreCase)
                    ? $" First set Input Profile ({media.ActiveInputProfile}) -> Custom so the toggle is visible, then turn 'Bypass System Audio Input Processing' OFF."
                    : " Turn 'Bypass System Audio Input Processing' OFF under Voice & Video -> Voice.";
                diag.Issues.Add(new DiscordVoiceIssue
                {
                    Id = "discord_bypass_eq_apo",
                    Severity = "warn",
                    Title = $"{clientName} Is Bypassing Your Equalizer APO Mic EQ",
                    Detail = $"Discord has 'Bypass System Audio Input Processing' enabled (AUDCLNT_STREAMOPTIONS_RAW), skipping your Equalizer APO broadcast EQ/preamp.{profileHint}",
                    FixAction = "fix_discord_voice_eq_bypass",
                    FixLabel = "1-Click Enable Equalizer APO in Discord"
                });
            }

            if (rnnoiseEnabled && media.NoiseCancellation)
            {
                diag.Issues.Add(new DiscordVoiceIssue
                {
                    Id = "discord_double_noise_gate",
                    Severity = "warn",
                    Title = "Double Noise Suppression Active (Equalizer APO RNNoise + Discord Krisp)",
                    Detail = "Running RNNoise VST in Equalizer APO at the same time as Discord Krisp can clip soft speech or cut out mid-sentence.",
                    FixAction = "fix_mic_discord_gain",
                    FixLabel = "1-Click Bypass RNNoise & Keep Clean Broadcast EQ"
                });
            }

            if (media.Mute || media.Deaf)
            {
                diag.Issues.Add(new DiscordVoiceIssue
                {
                    Id = "discord_muted",
                    Severity = "fail",
                    Title = media.Deaf ? $"{clientName} Is Self-Deafened" : $"{clientName} Mic Is Self-Muted",
                    Detail = "Your voice is currently muted inside Discord itself — unmute in Discord's bottom-left voice bar.",
                    FixAction = "open_discord_voice_settings",
                    FixLabel = "Open Discord Voice Settings"
                });
            }
            else if (media.InputVolume < 50)
            {
                diag.Issues.Add(new DiscordVoiceIssue
                {
                    Id = "discord_low_input_vol",
                    Severity = "warn",
                    Title = $"{clientName} Input Volume Is Low ({media.InputVolume:0}%)",
                    Detail = "Low Discord input volume makes your mic too quiet for friends even when Windows mic volume is 100%.",
                    FixAction = "open_discord_voice_settings",
                    FixLabel = "Open Discord Voice Settings"
                });
            }

            if (!string.IsNullOrWhiteSpace(media.InputDeviceId)
                && !media.InputDeviceId.Equals("default", StringComparison.OrdinalIgnoreCase)
                && activeCaptureIds != null && activeCaptureIds.Count > 0
                && !activeCaptureIds.Any(id => id.Equals(media.InputDeviceId, StringComparison.OrdinalIgnoreCase)
                    || id.Contains(media.InputDeviceId, StringComparison.OrdinalIgnoreCase)))
            {
                diag.Issues.Add(new DiscordVoiceIssue
                {
                    Id = "discord_stale_input_device",
                    Severity = "fail",
                    Title = $"{clientName} Bound to Disconnected Microphone",
                    Detail = $"Discord inputDeviceId ('{media.InputDeviceId}') does not match any currently connected Windows capture device.",
                    FixAction = "open_discord_voice_settings",
                    FixLabel = "Open Discord Voice Settings"
                });
            }
        }

        if (diag.Issues.Count == 0)
        {
            diag.Status = "pass";
            string subDesc = managedByDiscordAuto ? $"Automatic ({diag.AudioSubsystem})" : diag.AudioSubsystem;
            string extra = media.Parsed
                ? $" • Input: {media.InputDeviceId} ({media.InputVolume:0}%) • Mode: {media.Mode} • Bypass APO: {(media.BypassSystemInputProcessing ? "ON" : "OFF")}"
                : "";
            diag.Summary = $"{clientName} healthy (Audio Subsystem: {subDesc}{extra}).";
        }
        else
        {
            diag.Status = diag.Issues.Any(i => i.Severity == "fail") ? "fail" : "warn";
            diag.Summary = string.Join(" | ", diag.Issues.Select(i => i.Title));
            diag.PrimaryFixAction = diag.Issues[0].FixAction;
            diag.PrimaryFixLabel = diag.Issues[0].FixLabel;
        }
        return diag;
    }

    public DiscordVoiceDiagnostics InspectDiscordVoiceSettings(
        bool eqApoHookedCapture,
        bool rnnoiseEnabled,
        IReadOnlyCollection<string>? activeCaptureIds = null,
        bool forceRefresh = false)
    {
        if (PcProfileManager.PortableIsolatedMode)
        {
            return new DiscordVoiceDiagnostics
            {
                Installed = false,
                Status = "info",
                Summary = "Isolated portable test mode — host Discord config skipped."
            };
        }

        lock (_discordDiagLock)
        {
            if (!forceRefresh && _cachedDiscordDiag != null && (DateTime.UtcNow - _lastDiscordDiagUtc).TotalSeconds < 10)
                return _cachedDiscordDiag;
        }

        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var candidates = new (string Folder, string Label, string Proc)[]
        {
            ("discord", "Discord", "Discord"),
            ("discordptb", "Discord PTB", "DiscordPTB"),
            ("discordcanary", "Discord Canary", "DiscordCanary")
        };

        string? foundDir = null;
        string foundName = "Discord";
        string foundProc = "Discord";
        foreach (var (folder, label, procName) in candidates)
        {
            string dir = Path.Combine(appData, folder);
            if (Directory.Exists(dir) && File.Exists(Path.Combine(dir, "settings.json")))
            {
                foundDir = dir;
                foundName = label;
                foundProc = procName;
                break;
            }
        }

        if (foundDir == null)
        {
            var notFound = new DiscordVoiceDiagnostics
            {
                Installed = false,
                Status = "info",
                Summary = "Discord desktop app not detected on this PC."
            };
            lock (_discordDiagLock) { _cachedDiscordDiag = notFound; _lastDiscordDiagUtc = DateTime.UtcNow; }
            return notFound;
        }

        string settingsPath = Path.Combine(foundDir, "settings.json");
        string audioSub = "standard";
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(settingsPath, Encoding.UTF8));
            if (doc.RootElement.TryGetProperty("audioSubsystem", out var subEl) && subEl.ValueKind == JsonValueKind.String)
                audioSub = subEl.GetString() ?? "standard";
        }
        catch { }

        // Safely read-only inspect Discord Local Storage LevelDB using sequence-number ordering across .log WAL + Snappy .ldb SSTables!
        var mediaSnap = new DiscordMediaEngineSnapshot();
        try
        {
            string ldbDir = Path.Combine(foundDir, "Local Storage", "leveldb");
            if (Directory.Exists(ldbDir))
            {
                var latestRec = TryReadLatestDiscordMediaEngineRecord(ldbDir);
                if (latestRec.Found)
                {
                    var parsedLatest = ParseDiscordMediaEngineSnapshot(latestRec.ExtractedJson);
                    if (parsedLatest.Parsed)
                        mediaSnap = parsedLatest;
                }

                if (!mediaSnap.Parsed)
                {
                    var files = Directory.EnumerateFiles(ldbDir)
                        .Where(f => f.EndsWith(".log", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".ldb", StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(File.GetLastWriteTimeUtc)
                        .Take(12);

                    foreach (var fp in files)
                    {
                        try
                        {
                            using var fs = new FileStream(fp, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                            if (fs.Length is < 32 or > 16 * 1024 * 1024) continue;
                            byte[] buf = new byte[fs.Length];
                            int read = fs.Read(buf, 0, buf.Length);
                            bool isLdb = fp.EndsWith(".ldb", StringComparison.OrdinalIgnoreCase);
                            string? extracted = TryExtractDiscordMediaEngineText(buf.AsSpan(0, read), isLdb);
                            if (string.IsNullOrEmpty(extracted)) continue;
                            var parsed = ParseDiscordMediaEngineSnapshot(extracted);
                            if (parsed.Parsed)
                            {
                                mediaSnap = parsed;
                                break;
                            }
                        }
                        catch { }
                    }
                }
            }
        }
        catch { }

        bool isRunning = ActiveProcessSnapshotService.AnyProcessRunning(1000, foundProc);
        var result = EvaluateDiscordVoiceHealth(
            installed: true,
            isRunning: isRunning,
            clientName: foundName,
            settingsPath: settingsPath,
            audioSubsystem: audioSub,
            media: mediaSnap,
            eqApoHookedCapture: eqApoHookedCapture,
            rnnoiseEnabled: rnnoiseEnabled,
            activeCaptureIds: activeCaptureIds);

        lock (_discordDiagLock)
        {
            _cachedDiscordDiag = result;
            _lastDiscordDiagUtc = DateTime.UtcNow;
        }
        return result;
    }

    public async Task<object> FixDiscordAudioSubsystemAsync(bool relaunch = true)
    {
        if (PcProfileManager.PortableIsolatedMode)
            return new { ok = true, message = "Skipped Discord modification in isolated test mode." };

        var cur = InspectDiscordVoiceSettings(Directory.Exists(ApoConfigDir), false, null, forceRefresh: true);
        if (!cur.Installed || !File.Exists(cur.SettingsPath))
            return new { ok = false, message = "Discord desktop settings.json was not found on this PC." };

        // Modern Discord (1.0.9275+) with Automatic Audio Subsystem enabled in LevelDB overwrites settings.json on every launch;
        // guide directly to Discord's Voice & Video UI instead of futilely killing and restarting Discord!
        if (cur.MediaEngine.Parsed && cur.MediaEngine.AutomaticAudioSubsystem)
        {
            OpenDiscordVoiceSettings();
            return new
            {
                ok = true,
                managedByDiscordAuto = true,
                previousSubsystem = cur.AudioSubsystem,
                message = $"{cur.ClientName} currently has 'Automatic' Audio Subsystem enabled (which overrides settings.json on boot). Opened Discord Voice & Video — pick Audio Subsystem -> Standard manually if you hit dropouts!"
            };
        }

        string procName = cur.ClientName.Contains("PTB", StringComparison.OrdinalIgnoreCase)
            ? "DiscordPTB"
            : (cur.ClientName.Contains("Canary", StringComparison.OrdinalIgnoreCase) ? "DiscordCanary" : "Discord");

        string? discordExePath = null;
        bool wasRunning = false;
        try
        {
            var procs = Process.GetProcessesByName(procName);
            wasRunning = procs.Length > 0;
            foreach (var p in procs)
            {
                try { discordExePath ??= p.MainModule?.FileName; } catch { }
                try { p.Kill(entireProcessTree: false); } catch { }
                try { p.Dispose(); } catch { }
            }
            if (wasRunning) await Task.Delay(1200);
        }
        catch { }

        var (ok, prev, bak, err) = PatchDiscordSettingsFileToStandard(cur.SettingsPath);
        if (!ok)
            return new { ok = false, message = $"Could not patch Discord settings.json: {err}" };

        InvalidateDiscordVoiceCache();
        FlightRecorder.RecordEvent("Audio", "FixDiscordAudioSubsystem", $"Switched {cur.ClientName} audioSubsystem: '{prev}' -> 'standard'");
        UnifiedChangeLedger.RecordChange("Discord Voice", cur.SettingsPath, $"audioSubsystem={prev}", "audioSubsystem=standard", "revert_config_backup",
            new Dictionary<string, string> { ["targetPath"] = cur.SettingsPath, ["backupPath"] = bak });

        if (relaunch && wasRunning)
        {
            string? updateExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), procName, "Update.exe");
            if (File.Exists(updateExe))
                _runner.LaunchDetached(updateExe, $"--processStart {procName}.exe");
            else if (!string.IsNullOrWhiteSpace(discordExePath) && File.Exists(discordExePath))
                _runner.LaunchDetached(discordExePath);
        }

        string msg = $"Switched {cur.ClientName} audioSubsystem '{prev}' -> 'standard' (backup: {Path.GetFileName(bak)})"
                   + (relaunch && wasRunning ? " and relaunched Discord cleanly!" : "!");
        _runner.Log("Discord Voice Fix", msg);
        return new { ok = true, previousSubsystem = prev, newSubsystem = "standard", backupPath = bak, relaunched = relaunch && wasRunning, message = msg };
    }

    public async Task<object> FixDiscordBypassSystemInputProcessingAsync(bool relaunch = true)
    {
        if (PcProfileManager.PortableIsolatedMode)
            return new { ok = true, message = "Skipped Discord voice patch in isolated test mode." };

        var cur = InspectDiscordVoiceSettings(Directory.Exists(ApoConfigDir), false, null, forceRefresh: true);
        if (!cur.Installed || string.IsNullOrWhiteSpace(cur.SettingsPath) || !File.Exists(cur.SettingsPath))
            return new { ok = false, message = "Discord desktop installation was not detected on this PC." };

        string discordRoot = Path.GetDirectoryName(cur.SettingsPath) ?? "";
        string ldbDir = Path.Combine(discordRoot, "Local Storage", "leveldb");
        if (!Directory.Exists(ldbDir))
            return new { ok = false, message = "Discord Local Storage LevelDB directory not found." };

        string procName = cur.ClientName.Contains("PTB", StringComparison.OrdinalIgnoreCase)
            ? "DiscordPTB"
            : (cur.ClientName.Contains("Canary", StringComparison.OrdinalIgnoreCase) ? "DiscordCanary" : "Discord");

        string? discordExePath = null;
        bool wasRunning = false;
        try
        {
            var procs = Process.GetProcessesByName(procName);
            wasRunning = procs.Length > 0;
            foreach (var p in procs)
            {
                try { discordExePath ??= p.MainModule?.FileName; } catch { }
                try { _ = p.CloseMainWindow(); } catch { }
            }
            if (wasRunning) await Task.Delay(500);
            foreach (var p in Process.GetProcessesByName(procName))
            {
                try { discordExePath ??= p.MainModule?.FileName; } catch { }
                try { p.Kill(entireProcessTree: false); } catch { }
                try { p.WaitForExit(1500); } catch { }
                try { p.Dispose(); } catch { }
            }
            if (wasRunning) await Task.Delay(600);
        }
        catch { }

        var latest = TryReadLatestDiscordMediaEngineRecord(ldbDir);
        if (!latest.Found || latest.RawKey.Length == 0 || string.IsNullOrWhiteSpace(latest.ActiveLogPath))
        {
            if (relaunch && wasRunning) RelaunchDiscordMinimized(procName, discordExePath);
            return new { ok = false, message = "Could not locate Discord MediaEngineStore record inside LevelDB." };
        }

        var (patchOk, prevProfile, updatedJson, patchErr) = PatchDiscordMediaEngineBypassJson(latest.ExtractedJson);
        if (!patchOk)
        {
            if (relaunch && wasRunning) RelaunchDiscordMinimized(procName, discordExePath);
            return new { ok = false, message = $"Could not update Discord MediaEngineStore JSON: {patchErr}" };
        }

        // Preserve exact Chromium value encoding prefix byte (0x01 = UTF-8, 0x00 = UTF-16LE)
        byte prefixByte = latest.RawValue.Length > 0 && latest.RawValue[0] is 0x00 or 0x01 ? latest.RawValue[0] : (byte)0x01;
        byte[] encodedBody = prefixByte == 0x00 ? Encoding.Unicode.GetBytes(updatedJson) : Encoding.UTF8.GetBytes(updatedJson);
        byte[] updatedRawVal = new byte[1 + encodedBody.Length];
        updatedRawVal[0] = prefixByte;
        Buffer.BlockCopy(encodedBody, 0, updatedRawVal, 1, encodedBody.Length);

        // Save backup OUTSIDE Local Storage\leveldb so Chromium's LevelDB directory GC never touches or warns on it!
        string backupDir = Path.Combine(discordRoot, "ucc_leveldb_backup");
        string logBackupPath = "";
        try
        {
            Directory.CreateDirectory(backupDir);
            logBackupPath = Path.Combine(backupDir, Path.GetFileName(latest.ActiveLogPath) + ".ucc.bak");
            File.Copy(latest.ActiveLogPath, logBackupPath, overwrite: true);
            File.WriteAllText(Path.Combine(backupDir, "MediaEngineStore.prev.json"), latest.ExtractedJson, new UTF8Encoding(false));
        }
        catch { }

        ulong nextSeq = Math.Max(latest.GlobalMaxSeq, latest.RecordSeq) + 16UL;
        byte[] batchPayload = BuildLevelDbWalWriteBatchPayload(nextSeq, latest.RawKey, updatedRawVal);
        using (var logFs = new FileStream(latest.ActiveLogPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read))
        {
            AppendLevelDbWalRecord(logFs, batchPayload);
            logFs.Flush(flushToDisk: true);
        }

        // Also switch audioSubsystem -> standard if pinned to experimental/legacy without AutomaticAudioSubsystem
        bool switchedSubsystem = false;
        if (!cur.MediaEngine.AutomaticAudioSubsystem
            && cur.AudioSubsystem.ToLowerInvariant() is "experimental" or "legacy")
        {
            var subRes = PatchDiscordSettingsFileToStandard(cur.SettingsPath);
            switchedSubsystem = subRes.Ok;
        }

        InvalidateDiscordVoiceCache();
        var verified = InspectDiscordVoiceSettings(Directory.Exists(ApoConfigDir), false, null, forceRefresh: true);

        if (relaunch && wasRunning)
            RelaunchDiscordMinimized(procName, discordExePath);

        FlightRecorder.RecordEvent("Audio", "FixDiscordVoiceEqBypass",
            $"Enabled Equalizer APO in {cur.ClientName}: inputProfile '{prevProfile}' -> 'CUSTOM', bypassSystemInputProcessing -> false");
        UnifiedChangeLedger.RecordChange(
            "Discord Voice EQ APO",
            cur.ClientName,
            $"inputProfile={prevProfile}, bypassSystemInputProcessing=true",
            $"inputProfile=CUSTOM, bypassSystemInputProcessing=false{(switchedSubsystem ? ", audioSubsystem=standard" : "")}");

        string msg = $"Enabled Equalizer APO Mic EQ in {cur.ClientName} (Input Profile: {prevProfile} → Custom • Bypass System Audio Input Processing: OFF"
                   + (switchedSubsystem ? " • Audio Subsystem: Standard" : "")
                   + (relaunch && wasRunning ? " • Discord relaunched cleanly)!" : ")!");
        _runner.Log("Discord Voice Fix", msg);
        return new
        {
            ok = !verified.MediaEngine.BypassSystemInputProcessing,
            previousProfile = prevProfile,
            activeInputProfile = verified.MediaEngine.ActiveInputProfile,
            bypassSystemInputProcessing = verified.MediaEngine.BypassSystemInputProcessing,
            switchedSubsystem,
            backupPath = logBackupPath,
            relaunched = relaunch && wasRunning,
            message = msg
        };
    }

    private void RelaunchDiscordMinimized(string procName, string? discordExePath)
    {
        try
        {
            string updateExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), procName, "Update.exe");
            if (File.Exists(updateExe))
                _runner.LaunchDetached(updateExe, $"--processStart {procName}.exe --process-start-args \"--start-minimized\"");
            else if (!string.IsNullOrWhiteSpace(discordExePath) && File.Exists(discordExePath))
                _runner.LaunchDetached(discordExePath, "--start-minimized");
        }
        catch { }
    }

    public object OpenDiscordVoiceSettings()
    {
        try
        {
            _runner.LaunchDetached("cmd.exe", "/c start \"\" \"discord://-/settings/voice\"");
            return new
            {
                ok = true,
                message = "Opened Discord Voice & Video settings — set Input Profile -> Custom, turn 'Bypass System Audio Input Processing' OFF (to use Equalizer APO EQ), and click 'Let's Check' to hear your live mic!"
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Could not launch discord://-/settings/voice: {ex.Message}" };
        }
    }

    // =========================================================================
    // REALTEK ANALOG JACK TOPOLOGY & PINK-MIC HIJACK GUARD (3-Jack 5.1/7.1 Fix)
    // Uses properly marshaled IKsJackDescription COM structs (never NAudio 2.2.1's
    // buggy KsJackDescription wrapper which crashes with AccessViolationException!).
    // =========================================================================

    [StructLayout(LayoutKind.Sequential)]
    private struct KSJACK_DESCRIPTION_NATIVE
    {
        public uint ChannelMapping;
        public uint Color;
        public uint ConnectionType;
        public uint GeoLocation;
        public uint GenLocation;
        public uint PortConnection;
        [MarshalAs(UnmanagedType.Bool)]
        public bool IsConnected;
    }

    [ComImport, Guid("4509F757-2D46-4637-8E62-CE7DB944F57B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IKsJackDescriptionSafe
    {
        [PreserveSig] int GetJackCount(out uint pcJacks);
        [PreserveSig] int GetJackDescription(uint nJack, out KSJACK_DESCRIPTION_NATIVE pDescription);
    }

    [ComImport, Guid("AE2DE0E4-5BCA-4F2D-AA46-5D13F8FDB3A9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPartAnyActivate
    {
        int GetName([MarshalAs(UnmanagedType.LPWStr)] out string n);
        int GetLocalId(out uint id);
        int GetGlobalId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        int GetPartType(out int t);
        int GetSubType(out Guid g);
        int GetControlInterfaceCount(out uint c);
        int GetControlInterface(uint i, out IntPtr ci);
        int EnumPartsIncoming(out IntPtr pl);
        int EnumPartsOutgoing(out IntPtr pl);
        int GetTopologyObject(out IDeviceTopology to);
        [PreserveSig] int Activate(uint clsCtx, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
    }

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(ref Guid rclsid, IntPtr pUnkOuter, uint dwClsContext, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);

    private static readonly string[] JackGeoLabels =
    {
        "Unknown", "Rear", "Front", "Left", "Right", "Top", "Bottom",
        "RearPanel", "Riser", "InsideMobileLid", "DriveBay", "HDMI", "OutsideMobileLid", "ATAPI"
    };

    public sealed class RealtekJackEntry
    {
        public string EndpointId { get; set; } = "";
        public string EndpointName { get; set; } = "";
        public string Flow { get; set; } = "Render";
        public bool IsDefault { get; set; }
        public string GeoLocation { get; set; } = "Unknown";
        public string ColorHex { get; set; } = "#000000";
        public string ColorName { get; set; } = "Other";
        public uint ChannelMapping { get; set; }
        public string ChannelRole { get; set; } = "Audio";
        public bool IsConnected { get; set; }
    }

    public sealed class RealtekJackIssue
    {
        public string Id { get; set; } = "";
        public string Severity { get; set; } = "warn";
        public string Title { get; set; } = "";
        public string Detail { get; set; } = "";
        public string FixAction { get; set; } = "";
        public string FixLabel { get; set; } = "";
        public string TargetDeviceId { get; set; } = "";
    }

    public sealed class RealtekJackHealthReport
    {
        public bool HasRealtekAnalog { get; set; }
        public bool RealtekConsoleInstalled { get; set; }
        public string Status { get; set; } = "pass";
        public string Summary { get; set; } = "";
        public string PrimaryFixAction { get; set; } = "";
        public string PrimaryFixLabel { get; set; } = "";
        public string SuggestedMicId { get; set; } = "";
        public string SuggestedMicName { get; set; } = "";
        public List<RealtekJackEntry> Jacks { get; set; } = new();
        public List<RealtekJackIssue> Issues { get; set; } = new();
    }

    private readonly Lock _realtekJackLock = new();
    private RealtekJackHealthReport? _cachedRealtekJackReport;
    private DateTime _lastRealtekJackScanUtc = DateTime.MinValue;
    private bool? _realtekConsoleInstalledCache;

    public void InvalidateRealtekJackCache()
    {
        lock (_realtekJackLock) { _lastRealtekJackScanUtc = DateTime.MinValue; }
    }

    public static string ClassifyJackColorName(uint rgb)
    {
        uint r = (rgb >> 16) & 0xFF;
        uint g = (rgb >> 8) & 0xFF;
        uint b = rgb & 0xFF;
        if (r >= 0xC0 && b >= 0x80 && g <= 0xA8) return "Pink";
        if (g >= 0xB0 && r <= 0x60 && b <= 0x60) return "Green";
        if (b >= 0xB0 && r <= 0x60 && g <= 0x90) return "Blue";
        if (r >= 0xD0 && g >= 0x60 && g <= 0xC0 && b <= 0x40) return "Orange";
        if (r <= 0x35 && g <= 0x35 && b <= 0x35) return "Black";
        if (r >= 0x90 && g >= 0x90 && b >= 0x90) return "Grey";
        return "Other";
    }

    public static string DescribeJackChannelRole(string flow, uint chMap)
    {
        if (flow.Equals("Capture", StringComparison.OrdinalIgnoreCase)) return "Mic / Line In";
        if ((chMap & 0xC) != 0) return "Center / Subwoofer Out";
        if ((chMap & 0x30) != 0) return "Rear Surround Out";
        if ((chMap & 0x600) != 0) return "Side Surround Out";
        if ((chMap & 0x3) != 0) return "Front L/R Out";
        return chMap == 0 ? "Unused / Reassigned" : $"Audio Out (0x{chMap:X})";
    }

    public static RealtekJackHealthReport EvaluateRealtekJackHealth(
        IReadOnlyList<RealtekJackEntry> jacks,
        bool realtekConsoleInstalled,
        string? defaultCaptureId,
        string? defaultCaptureName)
    {
        var list = jacks?.ToList() ?? new List<RealtekJackEntry>();
        bool hasRealtek = list.Count > 0;
        var report = new RealtekJackHealthReport
        {
            HasRealtekAnalog = hasRealtek,
            RealtekConsoleInstalled = realtekConsoleInstalled,
            Status = "pass",
            Jacks = list
        };

        if (!hasRealtek)
        {
            report.Summary = "No Realtek analog motherboard jacks active (USB / HDMI / external DAC audio).";
            return report;
        }

        // 1. CRITICAL: Rear Pink Mic Jack hijacked by 5.1/7.1 Surround as Center/Subwoofer or Surround Output!
        var hijackedPink = list.FirstOrDefault(j =>
            j.IsConnected
            && j.Flow.Equals("Render", StringComparison.OrdinalIgnoreCase)
            && (j.GeoLocation.Equals("Rear", StringComparison.OrdinalIgnoreCase) || j.GeoLocation.Equals("RearPanel", StringComparison.OrdinalIgnoreCase))
            && j.ColorName.Equals("Pink", StringComparison.OrdinalIgnoreCase)
            && ((j.ChannelMapping & 0xC) != 0 || (j.ChannelMapping & 0x30) != 0 || (j.ChannelMapping & 0x600) != 0));

        if (hijackedPink != null)
        {
            report.Issues.Add(new RealtekJackIssue
            {
                Id = "realtek_pink_jack_hijacked",
                Severity = "fail",
                Title = $"Rear Pink Mic Jack Hijacked as {hijackedPink.ChannelRole}",
                Detail = $"Your plugged-in Rear Pink microphone jack is currently assigned to '{hijackedPink.EndpointName}' as {hijackedPink.ChannelRole} (ChMap 0x{hijackedPink.ChannelMapping:X}) because 5.1/7.1 Surround is enabled on a 3-jack Realtek board. Your rear headset mic cannot record audio until freed — open Realtek Audio Console → Speakers → switch 5.1/7.1 to Stereo (and under Device Advanced Settings pick 'Separate all input jacks').",
                FixAction = "open_realtek_audio_console",
                FixLabel = realtekConsoleInstalled ? "Open Realtek Audio Console" : "Open Windows Sound Panel"
            });
        }

        // 2. WARNING: Separate Rear Pink Mic & Front Pink Mic are BOTH connected, and Windows defaulted to Front Pink!
        var rearPinkCap = list.FirstOrDefault(j =>
            j.IsConnected
            && j.Flow.Equals("Capture", StringComparison.OrdinalIgnoreCase)
            && (j.GeoLocation.Equals("Rear", StringComparison.OrdinalIgnoreCase) || j.GeoLocation.Equals("RearPanel", StringComparison.OrdinalIgnoreCase))
            && j.ColorName.Equals("Pink", StringComparison.OrdinalIgnoreCase));

        var frontPinkCap = list.FirstOrDefault(j =>
            j.IsConnected
            && j.Flow.Equals("Capture", StringComparison.OrdinalIgnoreCase)
            && j.GeoLocation.Equals("Front", StringComparison.OrdinalIgnoreCase)
            && j.ColorName.Equals("Pink", StringComparison.OrdinalIgnoreCase));

        bool defaultIsFrontPink = frontPinkCap != null
            && !string.IsNullOrWhiteSpace(defaultCaptureId)
            && string.Equals(frontPinkCap.EndpointId, defaultCaptureId, StringComparison.OrdinalIgnoreCase);

        if (rearPinkCap != null && defaultIsFrontPink && !string.Equals(rearPinkCap.EndpointId, frontPinkCap!.EndpointId, StringComparison.OrdinalIgnoreCase))
        {
            report.SuggestedMicId = rearPinkCap.EndpointId;
            report.SuggestedMicName = rearPinkCap.EndpointName;
            report.Issues.Add(new RealtekJackIssue
            {
                Id = "realtek_front_mic_default_while_rear_plugged",
                Severity = "warn",
                Title = "Windows Default Mic Is Front Panel Instead of Rear Pink Headset Mic",
                Detail = $"Both Front Pink ('{frontPinkCap.EndpointName}') and Rear Pink ('{rearPinkCap.EndpointName}') report plugged in, and Windows defaulted to the Front Panel jack (which is often a dead combo-jack trigger from front speakers). Switch default mic to Rear Pink if your headset mic is plugged into the back of your PC.",
                FixAction = "switch_default_mic_rear_pink",
                FixLabel = "1-Click Switch Default Mic to Rear Pink",
                TargetDeviceId = rearPinkCap.EndpointId
            });
        }

        if (report.Issues.Any(i => i.Severity == "fail"))
            report.Status = "fail";
        else if (report.Issues.Count > 0)
            report.Status = "warn";
        else
            report.Status = "pass";

        var first = report.Issues.FirstOrDefault();
        report.PrimaryFixAction = first?.FixAction ?? "";
        report.PrimaryFixLabel = first?.FixLabel ?? "";

        if (report.Issues.Count == 0)
        {
            int connectedRear = list.Count(j => j.IsConnected && (j.GeoLocation == "Rear" || j.GeoLocation == "RearPanel"));
            int connectedFront = list.Count(j => j.IsConnected && j.GeoLocation == "Front");
            string micNote = rearPinkCap != null
                ? $"Rear Pink mic active ('{rearPinkCap.EndpointName}')"
                : (frontPinkCap != null ? $"Front Pink mic active ('{frontPinkCap.EndpointName}')" : "Analog outputs verified");
            report.Summary = $"{micNote} • {connectedRear} rear / {connectedFront} front connected jack(s) — no 5.1/7.1 pink-mic hijack.";
        }
        else
        {
            report.Summary = string.Join(" | ", report.Issues.Select(i => i.Title));
        }

        return report;
    }

    private bool DetectRealtekAudioConsoleInstalled()
    {
        if (_realtekConsoleInstalledCache.HasValue) return _realtekConsoleInstalledCache.Value;
        try
        {
            string pkgRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
            bool found = Directory.Exists(pkgRoot) && Directory.GetDirectories(pkgRoot, "RealtekSemiconductorCorp.RealtekAudioControl_*").Length > 0;
            if (!found)
            {
                string winApps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
                try { found = Directory.Exists(winApps) && Directory.GetDirectories(winApps, "RealtekSemiconductorCorp.RealtekAudioControl_*").Length > 0; } catch { }
            }
            _realtekConsoleInstalledCache = found;
            return found;
        }
        catch { return false; }
    }

    public RealtekJackHealthReport InspectRealtekJackHealth(bool forceRefresh = false)
    {
        lock (_realtekJackLock)
        {
            if (!forceRefresh && _cachedRealtekJackReport != null && (DateTime.UtcNow - _lastRealtekJackScanUtc).TotalSeconds < 15)
                return _cachedRealtekJackReport;
        }

        var entries = new List<RealtekJackEntry>();
        string defaultCapId = "";
        string defaultCapName = "";
        string defaultRenderId = "";

        try
        {
            using var naEn = new MMDeviceEnumerator();
            try
            {
                var defC = naEn.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
                defaultCapId = defC.ID;
                defaultCapName = GetCachedFriendlyName(defC);
            }
            catch { }
            try { defaultRenderId = naEn.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).ID; } catch { }

            var clsid = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
            var iidEnum = new Guid("A95664D2-9614-4F35-A746-DE8DB63617E6");
            if (CoCreateInstance(ref clsid, IntPtr.Zero, 23, ref iidEnum, out var enumObj) == 0 && enumObj is IMMDevEnum comEnum)
            {
                var iidTopo = new Guid("2A07407E-6497-4A18-9787-32F79BD0D98F");
                var iidJack = new Guid("4509F757-2D46-4637-8E62-CE7DB944F57B");

                foreach (var dev in naEn.EnumerateAudioEndPoints(DataFlow.All, DeviceState.Active))
                {
                    string name = GetCachedFriendlyName(dev);
                    if (!name.Contains("Realtek", StringComparison.OrdinalIgnoreCase)) continue;
                    string flow = dev.DataFlow == DataFlow.Capture ? "Capture" : "Render";
                    bool isDef = dev.DataFlow == DataFlow.Capture
                        ? string.Equals(dev.ID, defaultCapId, StringComparison.OrdinalIgnoreCase)
                        : string.Equals(dev.ID, defaultRenderId, StringComparison.OrdinalIgnoreCase);
                    try
                    {
                        comEnum.GetDevice(dev.ID, out var nativeDev);
                        if (nativeDev == null) continue;
                        if (nativeDev.Activate(ref iidTopo, 23, IntPtr.Zero, out var topoObj) != 0 || topoObj is not IDeviceTopology epTopo) continue;
                        epTopo.GetConnector(0, out var epConn);
                        if (epConn == null) continue;
                        epConn.GetConnectedTo(out var hwConn);
                        if (hwConn is not IPartAnyActivate hwPart) continue;
                        if (hwPart.Activate(23, ref iidJack, out var jackObj) != 0 || jackObj is not IKsJackDescriptionSafe jd) continue;
                        if (jd.GetJackCount(out uint count) != 0 || count == 0 || count > 16) continue;
                        for (uint i = 0; i < count; i++)
                        {
                            if (jd.GetJackDescription(i, out var d) != 0) continue;
                            string geo = d.GeoLocation < JackGeoLabels.Length ? JackGeoLabels[d.GeoLocation] : $"Geo{d.GeoLocation}";
                            string colorName = ClassifyJackColorName(d.Color);
                            entries.Add(new RealtekJackEntry
                            {
                                EndpointId = dev.ID,
                                EndpointName = name,
                                Flow = flow,
                                IsDefault = isDef,
                                GeoLocation = geo,
                                ColorHex = $"#{d.Color & 0xFFFFFF:X6}",
                                ColorName = colorName,
                                ChannelMapping = d.ChannelMapping,
                                ChannelRole = DescribeJackChannelRole(flow, d.ChannelMapping),
                                IsConnected = d.IsConnected
                            });
                        }
                    }
                    catch { }
                }
            }
        }
        catch { }

        var report = EvaluateRealtekJackHealth(entries, DetectRealtekAudioConsoleInstalled(), defaultCapId, defaultCapName);
        lock (_realtekJackLock)
        {
            _cachedRealtekJackReport = report;
            _lastRealtekJackScanUtc = DateTime.UtcNow;
        }
        return report;
    }

    public object OpenRealtekAudioConsole()
    {
        try
        {
            string? pfn = null;
            string pkgRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
            if (Directory.Exists(pkgRoot))
            {
                string? dir = Directory.GetDirectories(pkgRoot, "RealtekSemiconductorCorp.RealtekAudioControl_*").FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(dir)) pfn = Path.GetFileName(dir);
            }
            if (!string.IsNullOrWhiteSpace(pfn))
            {
                _runner.LaunchDetached("explorer.exe", $@"shell:AppsFolder\{pfn}!App");
                return new
                {
                    ok = true,
                    message = "Opened Realtek Audio Console — under Speakers switch 5.1/7.1 → Stereo (to free the Rear Pink mic jack), and under Device Advanced Settings select 'Separate all input jacks as independent input devices'."
                };
            }
            _runner.LaunchDetached("control.exe", "mmsys.cpl,,1");
            return new { ok = true, message = "Realtek Audio Console UWP app not detected — opened Windows Sound Recording Panel (mmsys.cpl) instead." };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Could not open Realtek Audio Console: {ex.Message}" };
        }
    }

    public object SwitchDefaultMicToRearPink()
    {
        try
        {
            var report = InspectRealtekJackHealth(forceRefresh: true);
            var rearPink = report.Jacks.FirstOrDefault(j =>
                j.IsConnected
                && j.Flow.Equals("Capture", StringComparison.OrdinalIgnoreCase)
                && (j.GeoLocation.Equals("Rear", StringComparison.OrdinalIgnoreCase) || j.GeoLocation.Equals("RearPanel", StringComparison.OrdinalIgnoreCase))
                && j.ColorName.Equals("Pink", StringComparison.OrdinalIgnoreCase));

            if (rearPink == null)
            {
                bool hijacked = report.Issues.Any(i => i.Id == "realtek_pink_jack_hijacked");
                return new
                {
                    ok = false,
                    message = hijacked
                        ? "Rear Pink is currently hijacked as a 5.1/7.1 Center/Subwoofer speaker output — open Realtek Audio Console first and switch Speakers to Stereo!"
                        : "No active Rear Pink microphone endpoint detected."
                };
            }

            SetDefaultAudioDeviceByRole(rearPink.EndpointId, "all");
            try
            {
                using var en = new MMDeviceEnumerator();
                var dev = en.GetDevice(rearPink.EndpointId);
                dev.AudioEndpointVolume.Mute = false;
                if (dev.AudioEndpointVolume.MasterVolumeLevelScalar < 0.70f)
                    dev.AudioEndpointVolume.MasterVolumeLevelScalar = 1.0f;
            }
            catch { }

            InvalidateRealtekJackCache();
            FlightRecorder.RecordEvent("Audio", "SwitchDefaultMicRearPink", $"Switched default + communications microphone to '{rearPink.EndpointName}'");
            UnifiedChangeLedger.RecordChange("Default Microphone", "Windows CoreAudio Default Capture", "Front Panel Pink", rearPink.EndpointName);
            return new
            {
                ok = true,
                deviceId = rearPink.EndpointId,
                deviceName = rearPink.EndpointName,
                message = $"Switched Windows Default & Communications Microphone to '{rearPink.EndpointName}' (unmuted & ready for Discord, apps, and browsers)!"
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Failed switching default mic to Rear Pink: {ex.Message}" };
        }
    }

    public object HealEqualizerApoAndFormats(bool force = false)
    {
        if (PcProfileManager.PortableIsolatedMode)
            return new { ok = true, message = "Skipped APO registry hook modification in isolated test mode." };
        if (!File.Exists(UniversalPlatformResolver.ResolveEqualizerApoDll()))
            return new { ok = false, message = "Equalizer APO is not installed on this PC." };

        lock (_apoHealLock)
        {
            var actions = new List<string>();
            try
            {
                string cfgFile = Path.Combine(ApoConfigDir, "config.txt");
                string cfgRaw = File.Exists(cfgFile) ? SafeReadText(cfgFile) : "";
                bool wiredEq = Regex.IsMatch(cfgRaw, @"(?im)^\s*Include:\s*" + Regex.Escape(Path.GetFileName(ActiveEqPath)));
                bool wiredMic = Regex.IsMatch(cfgRaw, @"(?im)^\s*Include:\s*" + Regex.Escape(Path.GetFileName(MicTxtPath)));
                bool compat16Active = File.Exists(FormatRecoveryFile);

                using var en = new MMDeviceEnumerator();
                var pc = (IPolicyConfigFormat)new PolicyConfigClientNative();

                // 1. Heal Render Headphone/Speaker Equalizer APO FxProperties Hook + Surround Format
                if (wiredEq || force)
                {
                    MMDevice? targetRender = null;
                    if (File.Exists(OwnerMicTxtPath))
                    {
                        foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                        {
                            if (GetCachedFriendlyName(d).Contains("Lautsprecher (Realtek", StringComparison.OrdinalIgnoreCase))
                            {
                                targetRender = d;
                                break;
                            }
                        }
                    }
                    if (targetRender == null)
                    {
                        try
                        {
                            var defR = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                            string nm = GetCachedFriendlyName(defR);
                            if (!NativeAudioRouterService.IsAnyVirtualDeviceName(nm)
                                && !nm.Contains("Steam Streaming", StringComparison.OrdinalIgnoreCase)
                                && !IsHdmiOrDisplayAudioName(nm))
                                targetRender = defR;
                        }
                        catch { }
                    }

                    if (targetRender != null)
                    {
                        string rName = GetCachedFriendlyName(targetRender);
                        if (force || !IsEqualizerApoHookedOnDevice("Render", targetRender.ID))
                        {
                            BackupEndpointFxPropertiesOnce("Render", targetRender.ID);
                            DeleteCompositeFxRegistryValues("Render", targetRender.ID, onlyEmptyStrings: false);
                            int hrSfx = SetFxPropertyStringNative(pc, targetRender.ID, 5, "{EACD2258-FCAC-4FF4-B36D-419E924A6D79}");
                            int hrEfx = SetFxPropertyStringNative(pc, targetRender.ID, 7, "{EC1CC9CE-FAED-4822-828A-82A81A6F018F}");
                            if (hrSfx == 0 && hrEfx == 0)
                            {
                                actions.Add($"Re-hooked Equalizer APO SFX+EFX on {rName}");
                                _runner.Log("Audio Self-Heal", $"Re-hooked Equalizer APO live on {rName} (clean CompositeFX)");
                                FlightRecorder.RecordEvent("Audio", "HealEqualizerApo", $"Re-hooked Equalizer APO SFX+EFX on {rName}", "audio-route");
                                UnifiedChangeLedger.RecordChange("Audio / Equalizer APO", rName, "APO Unhooked / Stale", "SFX+EFX Hooked");
                            }
                        }

                        // Protect 3-jack Realtek boards (e.g., ALC897 Rear Green + Rear Pink): NEVER force 5.1/7.1 surround
                        // when doing so hijacks a connected Rear Pink headset mic as Center/Subwoofer Out!
                        if (!compat16Active && File.Exists(OwnerMicTxtPath) && Directory.Exists(HrirDir) && rName.Contains("Lautsprecher (Realtek", StringComparison.OrdinalIgnoreCase))
                        {
                            var jackHealth = InspectRealtekJackHealth(forceRefresh: true);
                            bool protectRearPink = ShouldCapRealtekToStereoToProtectRearPink(jackHealth, rName);
                            var (curCh, curRate) = GetFastEndpointFormat(targetRender);
                            if (protectRearPink)
                            {
                                if (curCh > 2 || curRate != 48000)
                                {
                                    var fmtRes = ApplyBestFormatForDevice(targetRender.ID, "stereo", 48000);
                                    var fn = JsonSerializer.SerializeToNode(fmtRes);
                                    if (fn?["ok"]?.GetValue<bool>() == true && fn?["skipped"]?.GetValue<bool>() != true)
                                        actions.Add($"{rName} -> {fn["formatLabel"]?.GetValue<string>()} (protected Rear Pink Mic)");
                                }
                            }
                            else if (curCh <= 2 || curRate != 48000)
                            {
                                var fmtRes = ApplyBestFormatForDevice(targetRender.ID, "surround", 48000);
                                var fn = JsonSerializer.SerializeToNode(fmtRes);
                                if (fn?["ok"]?.GetValue<bool>() == true && fn?["skipped"]?.GetValue<bool>() != true)
                                    actions.Add($"{rName} -> {fn["formatLabel"]?.GetValue<string>()}");
                            }
                        }
                    }
                }

                // 2. Heal Capture Microphone Equalizer APO Hook (NEVER force-mutate user mic sample rate unless RNNoise VST is explicitly enabled!)
                if (wiredMic || force)
                {
                    MMDevice? targetMic = null;
                    if (File.Exists(OwnerMicTxtPath))
                    {
                        var activeCaps = en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).ToList();
                        targetMic = activeCaps.FirstOrDefault(d => GetCachedFriendlyName(d).Contains("Mic in at rear panel", StringComparison.OrdinalIgnoreCase))
                                 ?? activeCaps.FirstOrDefault(d => GetCachedFriendlyName(d).Contains("Mikrofon (Realtek", StringComparison.OrdinalIgnoreCase));
                    }
                    if (targetMic == null)
                    {
                        try { targetMic = en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications); } catch { }
                    }

                    if (targetMic != null)
                    {
                        string mName = GetCachedFriendlyName(targetMic);
                        if (force || !IsEqualizerApoHookedOnDevice("Capture", targetMic.ID))
                        {
                            BackupEndpointFxPropertiesOnce("Capture", targetMic.ID);
                            DeleteCompositeFxRegistryValues("Capture", targetMic.ID, onlyEmptyStrings: false);
                            int hrMicApo = SetFxPropertyStringNative(pc, targetMic.ID, 5, "{EACD2258-FCAC-4FF4-B36D-419E924A6D79}");
                            if (hrMicApo == 0)
                            {
                                actions.Add($"Re-hooked Equalizer APO on {mName}");
                                _runner.Log("Audio Self-Heal", $"Re-hooked Equalizer APO on {mName}");
                            }
                        }

                        // Only align mic to 48,000 Hz if user explicitly turned ON rnnoise_stereo.dll in MicTxtPath!
                        bool rnnoiseExplicitlyEnabled = File.Exists(MicTxtPath)
                            && Regex.IsMatch(SafeReadText(MicTxtPath), @"(?m)^\s*VSTPlugin:\s*Library\s+""rnnoise_stereo\.dll""", RegexOptions.IgnoreCase);
                        if (rnnoiseExplicitlyEnabled)
                        {
                            var (mCh, mRate) = GetFastEndpointFormat(targetMic);
                            if (mRate != 48000)
                            {
                                int useCh = mCh >= 1 ? mCh : 2;
                                var r24 = SetDeviceFormatNative(useCh, 24, 48000, targetMic.ID);
                                if (JsonSerializer.SerializeToNode(r24)?["ok"]?.GetValue<bool>() != true)
                                    SetDeviceFormatNative(useCh, 16, 48000, targetMic.ID);
                                _mixFormatCache.Clear();
                                actions.Add($"Aligned {mName} -> 48,000 Hz (RNNoise opt-in active)");
                            }
                        }
                    }
                }

                string msg = actions.Count > 0
                    ? string.Join(" • ", actions)
                    : "Equalizer APO hooks & surround format verified clean (zero empty CompositeFX overrides).";
                return new { ok = true, healedCount = actions.Count, actions, message = msg };
            }
            catch (Exception ex)
            {
                return new { ok = false, message = $"APO self-heal failed: {ex.Message}" };
            }
        }
    }

    public sealed class ParkedVirtualEndpointEntry
    {
        public string Id { get; set; } = "";
        public string Flow { get; set; } = "";
        public string Name { get; set; } = "";
        public string ParkedAt { get; set; } = "";
    }

    private static List<ParkedVirtualEndpointEntry> LoadParkedVirtualList()
    {
        try
        {
            if (File.Exists(ParkedVirtualAudioPath))
                return JsonSerializer.Deserialize<List<ParkedVirtualEndpointEntry>>(File.ReadAllText(ParkedVirtualAudioPath), UccJson.CaseInsensitive) ?? new();
        }
        catch { }
        return new List<ParkedVirtualEndpointEntry>();
    }

    public static int GetParkedVirtualAudioCount() => LoadParkedVirtualList().Count;

    public object ParkIdleVirtualAudioEndpoints(string? singleDeviceId = null)
    {
        if (PcProfileManager.PortableIsolatedMode)
            return new { ok = true, parkedCount = 0, message = "Skipped in isolated test mode." };
        bool isSingle = !string.IsNullOrWhiteSpace(singleDeviceId);
        if (!isSingle && ActiveProcessSnapshotService.AnyProcessRunning(1200, "voicemeeter", "voicemeeterpro", "voicemeeter8", "voicemeeter8x64"))
            return new { ok = false, message = "Voicemeeter is currently running — close Voicemeeter first before parking its virtual endpoints." };

        try
        {
            using var en = new MMDeviceEnumerator();
            string defR = "", defC = "";
            try { defR = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).ID; } catch { }
            try { defC = en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia).ID; } catch { }

            var pc = (IPolicyConfigFormat)new PolicyConfigClientNative();
            var saved = LoadParkedVirtualList();
            var seenIds = new HashSet<string>(saved.Select(x => x.Id), StringComparer.OrdinalIgnoreCase);
            int newlyParked = 0;

            foreach (var flow in new[] { DataFlow.Render, DataFlow.Capture })
            {
                foreach (var d in en.EnumerateAudioEndPoints(flow, DeviceState.Active))
                {
                    string nm = GetCachedFriendlyName(d);
                    if (isSingle)
                    {
                        if (!string.Equals(d.ID, singleDeviceId!.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                    }
                    else
                    {
                        if (!nm.Contains("Voicemeeter", StringComparison.OrdinalIgnoreCase)) continue;
                    }
                    if (d.ID == defR || d.ID == defC) continue;
                    if (pc.SetEndpointVisibility(d.ID, false) == 0)
                    {
                        newlyParked++;
                        if (seenIds.Add(d.ID))
                        {
                            saved.Add(new ParkedVirtualEndpointEntry
                            {
                                Id = d.ID,
                                Flow = flow == DataFlow.Render ? "Render" : "Capture",
                                Name = nm,
                                ParkedAt = DateTime.Now.ToString("s")
                            });
                        }
                    }
                }
            }

            Directory.CreateDirectory(Path.GetDirectoryName(ParkedVirtualAudioPath)!);
            File.WriteAllText(ParkedVirtualAudioPath, JsonSerializer.Serialize(saved, UccJson.Indented), new UTF8Encoding(false));
            _cachedRenderSummaries = null;
            _mixFormatCache.Clear();
            string msg = isSingle
                ? (newlyParked > 0 ? $"Parked endpoint cleanly ({saved.Count} total parked)." : "Endpoint is active default or not found.")
                : $"Parked {newlyParked} idle Voicemeeter virtual endpoint(s) ({saved.Count} ready for 1-click restore anytime).";
            _runner.Log("Audio Hygiene", msg);
            return new { ok = !isSingle || newlyParked > 0, newlyParked, parkedCount = saved.Count, parkedItems = saved, message = msg };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Could not park virtual endpoints: {ex.Message}" };
        }
    }

    public object RestoreParkedVirtualAudioEndpoints(string? singleDeviceId = null)
    {
        if (PcProfileManager.PortableIsolatedMode)
            return new { ok = true, restoredCount = 0, message = "Skipped in isolated test mode." };
        try
        {
            var saved = LoadParkedVirtualList();
            bool isSingle = !string.IsNullOrWhiteSpace(singleDeviceId);
            if (!isSingle && saved.Count == 0)
                return new { ok = true, restoredCount = 0, message = "No parked virtual audio endpoints to restore." };

            var pc = (IPolicyConfigFormat)new PolicyConfigClientNative();
            int restored = 0;
            if (isSingle)
            {
                if (pc.SetEndpointVisibility(singleDeviceId!.Trim(), true) == 0) restored++;
                saved.RemoveAll(x => string.Equals(x.Id, singleDeviceId.Trim(), StringComparison.OrdinalIgnoreCase));
                File.WriteAllText(ParkedVirtualAudioPath, JsonSerializer.Serialize(saved, UccJson.Indented), new UTF8Encoding(false));
            }
            else
            {
                foreach (var item in saved)
                {
                    if (!string.IsNullOrWhiteSpace(item.Id) && pc.SetEndpointVisibility(item.Id, true) == 0)
                        restored++;
                }
                saved.Clear();
                try { File.Delete(ParkedVirtualAudioPath); } catch { }
            }
            _cachedRenderSummaries = null;
            _mixFormatCache.Clear();
            string msg = $"Restored {restored} parked audio endpoint(s) live!";
            _runner.Log("Audio Hygiene", msg);
            return new { ok = true, restoredCount = restored, parkedCount = saved.Count, parkedItems = saved, message = msg };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Could not restore virtual endpoints: {ex.Message}" };
        }
    }

    public async Task<object> ExecuteBulkAudioActionAsync(string action, JsonElement body)
    {
        string act = (action ?? "").Trim().ToLowerInvariant();
        if (PcProfileManager.PortableIsolatedMode)
            return new { ok = true, action = act, affected = 0, message = $"Bulk audio action '{act}' verified (isolated mode)." };

        int affected = 0;
        switch (act)
        {
            case "mute_all_outputs":
            case "unmute_all_outputs":
            case "mute_all_mics":
            case "unmute_all_mics":
            case "reset_all_volumes":
            {
                bool isMic = act.Contains("mic");
                bool isReset = act == "reset_all_volumes";
                bool targetMute = act.StartsWith("mute_");
                int targetVol = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("volumePct", out var vp) && vp.ValueKind == JsonValueKind.Number
                    ? Math.Clamp(vp.GetInt32(), 0, 100) : 100;
                using var en = new MMDeviceEnumerator();
                var flow = isMic ? DataFlow.Capture : DataFlow.Render;
                foreach (var d in en.EnumerateAudioEndPoints(flow, DeviceState.Active))
                {
                    try
                    {
                        if (isReset) { d.AudioEndpointVolume.MasterVolumeLevelScalar = targetVol / 100f; d.AudioEndpointVolume.Mute = false; }
                        else d.AudioEndpointVolume.Mute = targetMute;
                        affected++;
                    }
                    catch { }
                }
                string lbl = isReset ? $"Reset {affected} output(s) to {targetVol}% (unmuted)" : $"{(targetMute ? "Muted" : "Unmuted")} {affected} {(isMic ? "microphone" : "output")}(s)";
                _runner.Log("Bulk Audio", lbl);
                return new { ok = true, action = act, affected, message = lbl + "!" };
            }
            case "mute_all_apps":
            case "unmute_all_apps":
            case "reset_all_app_volumes":
            {
                bool isReset = act == "reset_all_app_volumes";
                bool targetMute = act == "mute_all_apps";
                using var en = new MMDeviceEnumerator();
                foreach (var dev in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                {
                    try
                    {
                        var sessions = dev.AudioSessionManager.Sessions;
                        for (int i = 0; i < sessions.Count; i++)
                        {
                            var s = sessions[i];
                            if (s.GetProcessID == 0) continue;
                            if (isReset) { s.SimpleAudioVolume.Volume = 1.0f; s.SimpleAudioVolume.Mute = false; }
                            else s.SimpleAudioVolume.Mute = targetMute;
                            affected++;
                        }
                    }
                    catch { }
                }
                _cachedAudioApps = null;
                string lbl = isReset ? $"Reset {affected} app session volume(s) to 100%!" : $"{(targetMute ? "Muted" : "Unmuted")} {affected} active app audio session(s)!";
                return new { ok = true, action = act, affected, message = lbl };
            }
            case "route_all_apps":
            {
                string devId = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("deviceId", out var di) ? (di.GetString() ?? "") : "";
                string flow = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("flow", out var fl) ? (fl.GetString() ?? "render") : "render";
                var snap = JsonSerializer.SerializeToNode(GetActiveAudioAppSessions());
                var pids = snap?["apps"]?.AsArray().Select(a => a?["pid"]?.GetValue<int>() ?? 0).Where(p => p > 0).Distinct().ToList() ?? new();
                foreach (var pid in pids)
                {
                    RouteAppAudioEndpoint(pid, devId, flow);
                    affected++;
                }
                return new { ok = true, action = act, affected, message = $"Routed {affected} active app(s) ({flow})!" };
            }
            case "sync_best_format":
            {
                ApplyBestFormatForActiveChain("surround", 48000);
                return new { ok = true, action = act, message = "Synced optimal 24-bit 48 kHz channel format across active audio chain!" };
            }
            case "reset_all_dsp":
            {
                await ApplyHeadphoneEqPresetOrCustomAsync("neutral", null, null, null, null, false);
                return new { ok = true, action = act, message = "Reset headphone EQ to Neutral Reference clean pass!" };
            }
            default:
                return new { ok = false, message = $"Unknown bulk audio action: {act}" };
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WFX
    {
        public ushort tag, ch;
        public uint rate, avg;
        public ushort align, bits, cb, valid;
        public uint mask;
        public Guid sub;
    }

    private static string DescribeWfx(IntPtr p)
    {
        if (p == IntPtr.Zero) return "unknown";
        var w = ReadFormat(p);
        string kind = w.tag == 0xFFFE ? (w.sub == new Guid("00000003-0000-0010-8000-00aa00389b71") ? "float" : "PCM") : (w.tag == 3 ? "float" : "PCM");
        int effBits = w.tag == 0xFFFE ? w.valid : w.bits;
        return $"{w.ch}ch {w.rate}Hz {effBits}-bit {kind}";
    }

    private static IntPtr AllocWfx(int containerBits, int validBits, int rate, bool isFloat, int ch, uint mask)
    {
        var w = new WFX
        {
            tag = 0xFFFE,
            ch = (ushort)ch,
            rate = (uint)rate,
            bits = (ushort)containerBits,
            align = (ushort)(ch * containerBits / 8),
            cb = 22,
            valid = (ushort)validBits,
            mask = mask,
            sub = isFloat ? new Guid("00000003-0000-0010-8000-00aa00389b71") : new Guid("00000001-0000-0010-8000-00aa00389b71")
        };
        w.avg = w.rate * w.align;
        IntPtr m = Marshal.AllocCoTaskMem(Marshal.SizeOf<WFX>());
        Marshal.StructureToPtr(w, m, false);
        return m;
    }

    public Task<object> SetRealtekChannelFormatAsync(int channels, int bits = 24)
        => Task.FromResult(SetDeviceFormatNative(channels, bits, 48000, null));

    internal static bool ShouldCapRealtekToStereoToProtectRearPink(RealtekJackHealthReport? jackReport, string devName)
    {
        if (jackReport == null || !jackReport.HasRealtekAnalog) return false;
        if (string.IsNullOrWhiteSpace(devName) || !devName.Contains("Realtek", StringComparison.OrdinalIgnoreCase)) return false;
        // Front panel headphones endpoint never shares rear 5.1/7.1 jack retasking
        if (devName.Contains("Kopfhörer", StringComparison.OrdinalIgnoreCase)
            || devName.Contains("Headphone", StringComparison.OrdinalIgnoreCase)
            || devName.Contains("2nd output", StringComparison.OrdinalIgnoreCase))
            return false;

        if (jackReport.Issues.Any(i => string.Equals(i.Id, "realtek_pink_jack_hijacked", StringComparison.OrdinalIgnoreCase)))
            return true;

        bool hasRearPinkConnected = jackReport.Jacks.Any(j =>
            j.IsConnected
            && string.Equals(j.GeoLocation, "Rear", StringComparison.OrdinalIgnoreCase)
            && string.Equals(j.ColorName, "Pink", StringComparison.OrdinalIgnoreCase));
        if (!hasRearPinkConnected) return false;

        // 5-jack / 6-jack enthusiast motherboards expose dedicated Rear Orange (Center/Sub) + Rear Black (Surround) jacks.
        // On standard 3-jack Realtek boards (Green + Blue + Pink), Rear Orange/Black don't exist so 5.1/7.1 hijacks Rear Pink!
        bool hasDedicatedSurroundJacks = jackReport.Jacks.Any(j =>
            string.Equals(j.GeoLocation, "Rear", StringComparison.OrdinalIgnoreCase)
            && (string.Equals(j.ColorName, "Orange", StringComparison.OrdinalIgnoreCase)
                || string.Equals(j.ColorName, "Black", StringComparison.OrdinalIgnoreCase)));
        return !hasDedicatedSurroundJacks;
    }

    public object ApplyBestFormatForDevice(string? deviceId, string mode = "surround", int rate = 48000)
    {
        int useRate = rate >= 44100 ? rate : 48000;
        string normMode = (mode ?? "surround").ToLowerInvariant();

        try
        {
            using var en = new MMDeviceEnumerator();
            using var dev = !string.IsNullOrWhiteSpace(deviceId)
                ? en.GetDevice(deviceId) : en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            if (dev == null || dev.State != DeviceState.Active)
                return new { ok = false, message = "Selected audio device is offline." };

            string devName = GetCachedFriendlyName(dev);
            bool cappedStereo = normMode != "stereo" && ShouldCapRealtekToStereoToProtectRearPink(InspectRealtekJackHealth(forceRefresh: false), devName);
            (int Ch, int Bits)[] candidates = cappedStereo
                ? (normMode == "compat" ? new[] { (2, 16) } : new[] { (2, 24), (2, 16) })
                : normMode switch
                {
                    "stereo" => new[] { (2, 24), (2, 16) },
                    "compat" => new[] { (8, 16), (6, 16), (2, 16) },
                    _ => new[] { (8, 24), (6, 24), (2, 24), (2, 16) }
                };
            int curCh = 2, curRate = 48000;
            try
            {
                using var ac = dev.CreateAudioClient();
                var mix = ac.MixFormat;
                curCh = mix.Channels;
                curRate = mix.SampleRate;
            }
            catch { }

            // Avoid disruptive format renegotiation if the first/best target already matches
            if (candidates.Length > 0 && curCh == candidates[0].Ch && curRate == useRate)
            {
                return new
                {
                    ok = true,
                    deviceId = dev.ID,
                    deviceName = devName,
                    appliedChannels = curCh,
                    appliedBits = candidates[0].Bits,
                    appliedRate = curRate,
                    formatLabel = $"{ChannelLabel(curCh)} {candidates[0].Bits}-bit {curRate / 1000.0:0.#}kHz",
                    fellBack = false,
                    skipped = true
                };
            }

            string lastErr = "";
            for (int i = 0; i < candidates.Length; i++)
            {
                var (ch, bits) = candidates[i];
                var res = SetDeviceFormatNative(ch, bits, useRate, dev.ID);
                var node = JsonSerializer.SerializeToNode(res);
                if (node?["ok"]?.GetValue<bool>() == true)
                {
                    return new
                    {
                        ok = true,
                        deviceId = dev.ID,
                        deviceName = devName,
                        appliedChannels = ch,
                        appliedBits = bits,
                        appliedRate = useRate,
                        formatLabel = $"{ChannelLabel(ch)} {bits}-bit {useRate / 1000.0:0.#}kHz",
                        fellBack = i > 0,
                        skipped = false
                    };
                }
                lastErr = node?["message"]?.GetValue<string>() ?? "";
            }
            return new
            {
                ok = false,
                deviceId = dev.ID,
                deviceName = devName,
                appliedChannels = curCh,
                appliedBits = 24,
                appliedRate = curRate,
                formatLabel = $"{ChannelLabel(curCh)} {curRate / 1000.0:0.#}kHz (driver locked)",
                fellBack = true,
                error = lastErr
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, deviceId = deviceId ?? "", formatLabel = "Unavailable", error = ex.Message };
        }
    }

    public object ApplyBestFormatForActiveChain(string mode = "surround", int rate = 48000)
    {
        var (srcId, targetIds) = _router.GetActiveOutputDeviceIds();
        var ids = new List<string>();
        if (!string.IsNullOrWhiteSpace(srcId)) ids.Add(srcId);
        foreach (var tid in targetIds)
        {
            if (!ids.Contains(tid, StringComparer.OrdinalIgnoreCase)) ids.Add(tid);
        }

        if (ids.Count == 0)
        {
            var single = ApplyBestFormatForDevice(null, mode, rate);
            var sn = JsonSerializer.SerializeToNode(single);
            return new
            {
                ok = sn?["ok"]?.GetValue<bool>() ?? false,
                mode,
                count = 1,
                summaryLabel = sn?["formatLabel"]?.GetValue<string>() ?? mode,
                devices = new[] { single }
            };
        }

        var results = ids.Select(id => ApplyBestFormatForDevice(id, mode, rate)).ToList();
        var labels = results
            .Select(r =>
            {
                var n = JsonSerializer.SerializeToNode(r);
                return $"{n?["deviceName"]?.GetValue<string>()}: {n?["formatLabel"]?.GetValue<string>()}";
            })
            .ToList();
        return new
        {
            ok = true,
            mode,
            count = results.Count,
            summaryLabel = string.Join(" | ", labels.Take(3)),
            devices = results
        };
    }

    private List<(string Id, string Name, int Channels, int SampleRate, bool IsDefault, bool IsTv)>? _cachedRenderSummaries;
    private DateTime _cachedRenderSummariesUtc = DateTime.MinValue;

    public List<(string Id, string Name, int Channels, int SampleRate, bool IsDefault, bool IsTv)> GetActiveRenderDeviceSummaries()
    {
        if (_cachedRenderSummaries != null && _mixFormatCache.Count > 0 && (DateTime.UtcNow - _cachedRenderSummariesUtc).TotalSeconds < 20)
            return _cachedRenderSummaries;

        var list = new List<(string Id, string Name, int Channels, int SampleRate, bool IsDefault, bool IsTv)>();
        try
        {
            using var en = new MMDeviceEnumerator();
            string defId = "";
            try { defId = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).ID; } catch { }
            foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                string nm = GetCachedFriendlyName(d);
                if (nm.Contains("Virtual", StringComparison.OrdinalIgnoreCase) && !nm.Contains("Headset", StringComparison.OrdinalIgnoreCase)) continue;
                int ch = 2, rate = 48000;
                try
                {
                    if (_mixFormatCache.TryGetValue(d.ID, out var fmt) && (DateTime.UtcNow - fmt.CachedUtc).TotalSeconds < 60)
                    {
                        ch = fmt.Channels;
                        rate = fmt.Rate;
                    }
                    else
                    {
                        using var ac = d.CreateAudioClient();
                        var mix = ac.MixFormat;
                        ch = mix.Channels;
                        rate = mix.SampleRate;
                        _mixFormatCache[d.ID] = (ch, rate, DateTime.UtcNow);
                    }
                }
                catch { }
                bool isTv = nm.Contains("LG TV", StringComparison.OrdinalIgnoreCase) || nm.Contains("SSCR2", StringComparison.OrdinalIgnoreCase) ||
                            nm.Contains("SAMSUNG", StringComparison.OrdinalIgnoreCase) || nm.Contains("SONY TV", StringComparison.OrdinalIgnoreCase);
                list.Add((d.ID, nm, ch, rate, d.ID.Equals(defId, StringComparison.OrdinalIgnoreCase), isTv));
            }
            _cachedRenderSummaries = list;
            _cachedRenderSummariesUtc = DateTime.UtcNow;
        }
        catch { }
        return list;
    }

    private static string ChannelLabel(int ch) => ch switch
    {
        8 => "7.1",
        6 => "5.1",
        2 => "2.0",
        1 => "1.0",
        _ => $"{ch}ch"
    };

    public object SetDeviceFormatNative(int channels, int bits = 24, int rate = 48000, string? deviceId = null)
    {
        _mixFormatCache.Clear();
        try
        {
            using var en = new MMDeviceEnumerator();
            using var dev = !string.IsNullOrWhiteSpace(deviceId)
                ? en.GetDevice(deviceId) : en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            if (dev == null || dev.State != DeviceState.Active)
                return new { ok = false, message = "Selected audio device is offline." };

            string devName = GetCachedFriendlyName(dev);
            var p = (IPolicyConfigFormat)new PolicyConfigClientNative();
            p.GetDeviceFormat(dev.ID, 0, out IntPtr curPtr);
            string before = DescribeWfx(curPtr);
            var cur = ReadFormat(curPtr);
            if (curPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(curPtr);

            int reqCh = channels > 0 ? channels : (cur.ch > 0 ? cur.ch : 2);
            int useBits = bits > 0 ? bits : 24;
            int useRate = rate >= 44100 ? rate : 48000;
            int container = useBits == 16 ? 16 : 32;
            uint mask = reqCh == 8 ? 0x63Fu : reqCh == 6 ? 0x3Fu : reqCh == 2 ? 0x3u : 0x4u;

            IntPtr ep = AllocWfx(container, useBits, useRate, false, reqCh, mask);
            IntPtr mix = AllocWfx(32, 32, useRate, true, reqCh, mask);
            int hr;
            try
            {
                // Match Windows mmsys.cpl: pass IntPtr.Zero for mixFormat first so Audiosrv computes internal graph MixFormat cleanly!
                hr = p.SetDeviceFormat(dev.ID, ep, IntPtr.Zero);
                if (hr != 0)
                    hr = p.SetDeviceFormat(dev.ID, ep, mix);
            }
            finally { Marshal.FreeCoTaskMem(ep); Marshal.FreeCoTaskMem(mix); }

            p.GetDeviceFormat(dev.ID, 0, out IntPtr afterPtr);
            string after = DescribeWfx(afterPtr);
            var measured = ReadFormat(afterPtr);
            if (afterPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(afterPtr);
            if (hr == 0 && (measured.ch != reqCh || measured.rate != useRate ||
                (measured.tag == 0xFFFE ? measured.valid : measured.bits) != useBits))
                return new { ok = false, deviceName = devName, before, after, message = $"Requested format not verified. Windows reports {after}." };

            if (hr != 0)
            {
                string why = (uint)hr == 0x88890008
                    ? "Driver rejected that channel/bit-depth format (note: Realtek MultiStream locks analog outputs to 2.0 stereo; disable MultiStream in Realtek Console for 7.1, or use HeSuVi Full3D)."
                    : $"Windows returned HRESULT 0x{hr:X8}.";
                return new { ok = false, deviceName = devName, before, after, hr = $"0x{hr:X8}", message = $"{devName}: could not switch to {reqCh}ch {useBits}-bit {useRate}Hz — {why}" };
            }

            InvalidateRealtekJackCache();
            string surroundWarn = "";
            if (reqCh >= 6 && devName.Contains("Realtek", StringComparison.OrdinalIgnoreCase))
            {
                var jackAfter = InspectRealtekJackHealth(forceRefresh: true);
                if (jackAfter.Issues.Any(i => i.Id == "realtek_pink_jack_hijacked"))
                    surroundWarn = " WARNING: Switching to 5.1/7.1 on a 3-jack Realtek board hijacked your Rear Pink Mic jack as Center/Subwoofer output — switch back to Stereo if your rear headset mic stops recording!";
            }
            _runner.Log("Audio Format", $"{devName}: {before} -> {after}{surroundWarn}");
            return new { ok = true, deviceName = devName, before, after, warning = surroundWarn.Trim(), message = $"{devName}: switched format to {after}.{surroundWarn}" };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Format switch failed: {ex.Message}" };
        }
    }

    public async Task<object> PlayDeviceTestChimeAsync(string deviceIdOrAlias)
    {
        EnsureRealtekMultiStreamEnabled(force: true);
        try
        {
            return await Task.Run(async () =>
            {
                using var enumerator = new MMDeviceEnumerator();
                MMDevice? target = null;
                foreach (var d in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                {
                    if (string.Equals(d.ID, deviceIdOrAlias, StringComparison.OrdinalIgnoreCase))
                    {
                        target = d;
                        break;
                    }
                    if (deviceIdOrAlias.Equals("logitech", StringComparison.OrdinalIgnoreCase) &&
                        (d.FriendlyName.Contains("Kopfhörer (Realtek", StringComparison.OrdinalIgnoreCase) ||
                         d.FriendlyName.Contains("Headphones (Realtek", StringComparison.OrdinalIgnoreCase) ||
                         d.FriendlyName.Contains("2nd", StringComparison.OrdinalIgnoreCase)))
                    {
                        target = d;
                        break;
                    }
                }

                if (target == null)
                    return (object)new { ok = false, message = $"Active output device '{deviceIdOrAlias}' not found." };

                target.AudioEndpointVolume.Mute = false;
                if (target.AudioEndpointVolume.MasterVolumeLevelScalar < 0.12f)
                {
                    bool isHeadset = target.FriendlyName.Contains("Lautsprecher (Realtek", StringComparison.OrdinalIgnoreCase)
                                  || target.FriendlyName.Contains("Razer", StringComparison.OrdinalIgnoreCase);
                    target.AudioEndpointVolume.MasterVolumeLevelScalar = isHeadset ? 0.38f : 0.65f;
                }

                using var targetAc = target.CreateAudioClient();
                var mix = targetAc.MixFormat;
                int sampleRate = mix.SampleRate > 0 ? mix.SampleRate : 48000;
                int ch = Math.Max(1, mix.Channels);
                int bps = Math.Max(2, mix.BitsPerSample / 8);
                bool isFloat = bps == 4 && (mix.Encoding == WaveFormatEncoding.IeeeFloat || mix.Encoding == WaveFormatEncoding.Extensible);

                int totalFrames = (int)(sampleRate * 0.80); // 0.80s stereo L -> R -> warm C-major triad chime in native MixFormat
                byte[] pcmBytes = new byte[totalFrames * ch * bps];
                for (int n = 0; n < totalFrames; n++)
                {
                    double t = (double)n / sampleRate;
                    double env = t < 0.03 ? (t / 0.03) : Math.Exp(-3.2 * (t - 0.03));
                    double c5 = Math.Sin(2.0 * Math.PI * 523.25 * t);
                    double e5 = t >= 0.18 ? Math.Sin(2.0 * Math.PI * 659.25 * (t - 0.18)) : 0.0;
                    double g5 = t >= 0.36 ? Math.Sin(2.0 * Math.PI * 783.99 * (t - 0.36)) : 0.0;

                    double leftD = Math.Clamp(0.26 * env * (0.70 * c5 + 0.20 * e5 + 0.45 * g5), -0.95, 0.95);
                    double rightD = Math.Clamp(0.26 * env * (0.20 * c5 + 0.70 * e5 + 0.45 * g5), -0.95, 0.95);

                    int offset = n * ch * bps;
                    if (isFloat)
                    {
                        Buffer.BlockCopy(BitConverter.GetBytes((float)leftD), 0, pcmBytes, offset, 4);
                        if (ch >= 2) Buffer.BlockCopy(BitConverter.GetBytes((float)rightD), 0, pcmBytes, offset + 4, 4);
                    }
                    else
                    {
                        short sl = (short)Math.Clamp(leftD * 32767.0, -32767, 32767);
                        short srS = (short)Math.Clamp(rightD * 32767.0, -32767, 32767);
                        pcmBytes[offset] = (byte)(sl & 0xFF);
                        pcmBytes[offset + 1] = (byte)((sl >> 8) & 0xFF);
                        if (ch >= 2)
                        {
                            pcmBytes[offset + 2] = (byte)(srS & 0xFF);
                            pcmBytes[offset + 3] = (byte)((srS >> 8) & 0xFF);
                        }
                    }
                }

                float maxMeasuredPeak = 0f;
                using var ms = new MemoryStream(pcmBytes);
                using var raw = new RawSourceWaveStream(ms, mix);
#pragma warning disable CS0618
                WasapiOut wasapi;
                try
                {
                    wasapi = new WasapiOut(target, AudioClientShareMode.Shared, false, 40);
                    wasapi.Init(raw);
                }
                catch
                {
                    ms.Position = 0;
                    wasapi = new WasapiOut(target, AudioClientShareMode.Shared, true, 50);
                    wasapi.Init(raw);
                }
#pragma warning restore CS0618
                using (wasapi)
                {
                    wasapi.Play();
                    while (wasapi.PlaybackState == PlaybackState.Playing)
                    {
                        try
                        {
                            float p = target.AudioMeterInformation.MasterPeakValue;
                            if (p > maxMeasuredPeak) maxMeasuredPeak = p;
                        }
                        catch { }
                        await Task.Delay(35);
                    }
                }

                double peakPct = Math.Round(maxMeasuredPeak * 100.0, 1);
                int volPct = (int)Math.Round(target.AudioEndpointVolume.MasterVolumeLevelScalar * 100);
                string devName = target.FriendlyName;
                _runner.Log("Speaker Test", $"Chime on {devName} -> Peak {peakPct}% (Vol {volPct}%)");
                return new
                {
                    ok = true,
                    signalDetected = peakPct > 0.5,
                    deviceId = target.ID,
                    deviceName = devName,
                    measuredPeakPct = peakPct,
                    volumePct = volPct,
                    message = peakPct > 0.5
                        ? $"Played stereo L->R->Chord chime on '{devName}' — Live Peak: {peakPct}% (Vol {volPct}%)."
                        : $"Sent chime to '{devName}' (Vol {volPct}%), but Windows peak meter stayed at 0% (check cable/jack/display power or receiver mute)."
                };
            });
        }
        catch (Exception ex)
        {
            _runner.Log("Speaker Test", "Test Chime Error", ex.Message, true);
            return new { ok = false, message = $"Test chime failed: {ex.Message}" };
        }
    }

    // --- HEADPHONE EQ, SCENE EQ PRESETS & 52-ROOM HESUVI DE-DUPLICATED CUSTOMIZER ---
    private object ParseHeadphoneEqState()
    {
        string raw = File.Exists(ActiveEqPath) ? File.ReadAllText(ActiveEqPath) : "";
        string activeProfile = raw.Contains("ScenePreset: competitive_footsteps", StringComparison.OrdinalIgnoreCase) ? "competitive_footsteps"
            : raw.Contains("ScenePreset: cinema_harman", StringComparison.OrdinalIgnoreCase) ? "cinema_harman"
            : raw.Contains("ScenePreset: hires_flat", StringComparison.OrdinalIgnoreCase) ? "hires_flat"
            : raw.Contains("ScenePreset: night_dynamic", StringComparison.OrdinalIgnoreCase) ? "night_dynamic"
            : raw.Contains("Cinematic", StringComparison.OrdinalIgnoreCase) ? "cinematic"
            : raw.Contains("Custom", StringComparison.OrdinalIgnoreCase) ? "custom"
            : raw.Contains("3100 Hz", StringComparison.OrdinalIgnoreCase) ? "racing"
            : raw.Contains("Preamp: 0 dB", StringComparison.OrdinalIgnoreCase) || raw.Contains("Preamp: 0.0 dB", StringComparison.OrdinalIgnoreCase) ? "natural"
            : "neutral";

        double bassGain = ExtractFilterGain(raw, 95, 105, 6.0);
        double mudGain = ExtractFilterGain(raw, 210, 220, -1.2);
        double trebleGain = ExtractFilterGain(raw, 8200, 8200, -2.2);
        double airGain = ExtractFilterGain(raw, 11500, 11500, 1.5);

        return new { activeProfile, bassGain, mudGain, trebleGain, airGain };
    }

    public static (bool FileExists, bool ActiveConvolution, string ActiveHrir, string Mode) ParseNativeHeSuViText(string? rawText, bool fileExists = true)
    {
        if (!fileExists || string.IsNullOrWhiteSpace(rawText))
            return (false, false, "", "Off");

        var m = Regex.Match(
            rawText,
            @"(?im)^\s*(?!#|\*|;)(?:Convolution|Conv)\s*:\s*""?(?:[^""\r\n]*?hrir[\\/])?([^""\r\n;\\/]+\.wav)""?",
            RegexOptions.IgnoreCase);

        if (!m.Success)
            return (true, false, "", "Off");

        string wav = Path.GetFileName(m.Groups[1].Value.Trim());
        bool hasStereoUpmix = rawText.Contains("Else:", StringComparison.OrdinalIgnoreCase)
                           || rawText.Contains("upmix", StringComparison.OrdinalIgnoreCase);
        return (true, true, wav, hasStereoUpmix ? "Full3D" : "SurroundOnly");
    }

    internal static bool ConvolutionConflict(string config,string eq,string native,string cinematic)
    {
        int Count(string text,string name)=>Regex.Matches(text,@"(?im)^\s*Include:\s*"+name+@"\s*$").Count;
        int active=ParseNativeHeSuViText(native).ActiveConvolution?Count(config,@"HeSuVi[\\/]hesuvi\.txt"):0;
        if(ParseNativeHeSuViText(cinematic).ActiveConvolution)
            active+=Count(config,@"hesuvi-cinematic\.txt")+Count(eq,@"hesuvi-cinematic\.txt");
        return active>1;
    }

    private static (string Mode, string ActiveHrir, string Source, bool NativeIncludedInConfig, bool UccIncludedInConfig) ResolveEffectiveHeSuViStatus(string? configRaw)
    {
        string cfg = configRaw ?? "";
        bool nativeInCfg = Regex.IsMatch(cfg, @"(?im)^\s*(?!#)Include:\s*HeSuVi[\\/]hesuvi\.txt\s*$");
        bool uccInCfg = Regex.IsMatch(cfg, @"(?im)^\s*(?!#)Include:\s*hesuvi-cinematic\.txt\s*$");
        bool nativeExists = File.Exists(NativeHesuviTxtPath);
        var nativeParsed = nativeExists
            ? ParseNativeHeSuViText(SafeReadText(NativeHesuviTxtPath), fileExists: true)
            : (FileExists: false, ActiveConvolution: false, ActiveHrir: "", Mode: "Off");

        // When HeSuVi\hesuvi.txt is actively included in config.txt and has an active HRIR from HeSuVi.exe GUI, reflect it live!
        if (nativeInCfg && nativeParsed.ActiveConvolution && !string.IsNullOrWhiteSpace(nativeParsed.ActiveHrir))
        {
            return (nativeParsed.Mode, nativeParsed.ActiveHrir, "HeSuVi.exe", true, uccInCfg);
        }

        string curHrir = "atmos.wav";
        string hesuviMode = "SurroundOnly";
        if (File.Exists(HesuviCinPath))
        {
            string htxt = SafeReadText(HesuviCinPath);
            var mh = Regex.Match(htxt, @"(?im)^\s*(?!#)(?:Convolution|Conv)\s*:\s*""?(?:[^""\r\n]*?hrir[\\/])?([^""\r\n;\\/]+\.wav)""?");
            if (mh.Success) curHrir = Path.GetFileName(mh.Groups[1].Value.Trim());
            if (htxt.Contains("OFF", StringComparison.OrdinalIgnoreCase) || !Regex.IsMatch(htxt, @"(?im)^\s*(?!#)(?:Convolution|Conv)\s*:"))
                hesuviMode = "Off";
            else if (htxt.Contains("Else:", StringComparison.OrdinalIgnoreCase))
                hesuviMode = "Full3D";
            else
                hesuviMode = "SurroundOnly";
        }
        else if (nativeInCfg && nativeExists && !nativeParsed.ActiveConvolution)
        {
            if (!string.IsNullOrWhiteSpace(nativeParsed.ActiveHrir))
                curHrir = nativeParsed.ActiveHrir;
            return ("Off", curHrir, "HeSuVi.exe", true, uccInCfg);
        }

        return (hesuviMode, curHrir, "UCC", nativeInCfg, uccInCfg);
    }

    private static bool ShouldEmbedHesuviCinematicInsideEqFile()
    {
        if (!File.Exists(HesuviCinPath)) return false;
        string cfgPath = Path.Combine(ApoConfigDir, "config.txt");
        string cfg = File.Exists(cfgPath) ? SafeReadText(cfgPath) : "";
        // Never embed Include: hesuvi-cinematic.txt inside ActiveEqPath if config.txt already includes HeSuVi\hesuvi.txt OR hesuvi-cinematic.txt directly!
        if (Regex.IsMatch(cfg, @"(?im)^\s*(?!#)Include:\s*hesuvi-cinematic\.txt\s*$"))
            return false;
        if (Regex.IsMatch(cfg, @"(?im)^\s*(?!#)Include:\s*HeSuVi[\\/]hesuvi\.txt\s*$")
            && File.Exists(NativeHesuviTxtPath)
            && ParseNativeHeSuViText(SafeReadText(NativeHesuviTxtPath), true).ActiveConvolution)
        {
            return false;
        }
        return true;
    }

    /// <summary>
    /// Pure config.txt + EQ-file de-duplicator: guarantees Equalizer APO never activates both
    /// HeSuVi\hesuvi.txt and hesuvi-cinematic.txt (or duplicate hesuvi-cinematic.txt includes) simultaneously.
    /// </summary>
    public static (bool ConfigChanged, string UpdatedConfig, bool EqFileChanged, string UpdatedEqFile) DeduplicateHeSuViIncludesPure(
        string configText,
        string eqFileText,
        bool nativeHesuviHasActiveConv,
        bool uccHesuviHasActiveConv,
        bool preferUccCinematic)
    {
        string cfg = configText ?? "";
        string eq = eqFileText ?? "";
        bool cfgChanged = false;
        bool eqChanged = false;

        var nativeIncRx = new Regex(@"(?im)^(\s*)Include:\s*HeSuVi[\\/]hesuvi\.txt\s*$");
        var uccIncRx = new Regex(@"(?im)^(\s*)Include:\s*hesuvi-cinematic\.txt\s*$");

        bool nativeInCfg = nativeIncRx.IsMatch(cfg);
        bool uccInCfg = uccIncRx.IsMatch(cfg);
        bool uccInEq = uccIncRx.IsMatch(eq);

        // 1. If BOTH native HeSuVi\hesuvi.txt and UCC hesuvi-cinematic.txt are actively convolving, disable one cleanly
        if (nativeInCfg && nativeHesuviHasActiveConv && (uccInCfg || uccInEq) && uccHesuviHasActiveConv)
        {
            if (preferUccCinematic)
            {
                cfg = nativeIncRx.Replace(cfg, "$1# Include: HeSuVi\\hesuvi.txt");
                cfgChanged = true;
                nativeInCfg = false;
            }
            else
            {
                if (uccInCfg)
                {
                    cfg = uccIncRx.Replace(cfg, "$1# Include: hesuvi-cinematic.txt");
                    cfgChanged = true;
                    uccInCfg = false;
                }
                if (uccInEq)
                {
                    eq = uccIncRx.Replace(eq, "$1# Include: hesuvi-cinematic.txt");
                    eqChanged = true;
                    uccInEq = false;
                }
            }
        }

        // 2. If hesuvi-cinematic.txt is included in BOTH top-level config.txt AND inside ActiveEqPath, keep only top-level config.txt
        if (uccInCfg && uccInEq)
        {
            eq = uccIncRx.Replace(eq, "$1# Include: hesuvi-cinematic.txt");
            eqChanged = true;
        }

        return (cfgChanged, cfg, eqChanged, eq);
    }

    private bool TryAutoDeduplicateHeSuViConfigOnDisk(bool preferUccCinematic)
    {
        try
        {
            string cfgPath = Path.Combine(ApoConfigDir, "config.txt");
            if (!File.Exists(cfgPath)) return false;

            string cfgRaw = SafeReadText(cfgPath);
            string eqRaw = File.Exists(ActiveEqPath) ? SafeReadText(ActiveEqPath) : "";
            bool nativeActive = File.Exists(NativeHesuviTxtPath)
                             && ParseNativeHeSuViText(SafeReadText(NativeHesuviTxtPath), true).ActiveConvolution;
            bool uccActive = File.Exists(HesuviCinPath)
                          && Regex.IsMatch(SafeReadText(HesuviCinPath), @"(?im)^\s*(?!#)(?:Convolution|Conv)\s*:");

            var (cfgChanged, newCfg, eqChanged, newEq) = DeduplicateHeSuViIncludesPure(
                cfgRaw, eqRaw, nativeActive, uccActive, preferUccCinematic);

            if (cfgChanged)
            {
                if (!File.Exists(cfgPath + ".ucc.bak"))
                    File.Copy(cfgPath, cfgPath + ".ucc.bak", overwrite: false);
                File.WriteAllText(cfgPath, newCfg, new UTF8Encoding(false));
            }
            if (eqChanged && File.Exists(ActiveEqPath))
            {
                File.WriteAllText(ActiveEqPath, newEq, new UTF8Encoding(false));
            }
            if (cfgChanged || eqChanged)
            {
                _runner.Log("HeSuVi Guard", "Prevented double binaural 7.1 convolution between HeSuVi\\hesuvi.txt and hesuvi-cinematic.txt");
            }
            return cfgChanged || eqChanged;
        }
        catch
        {
            return false;
        }
    }

    private static double ExtractFilterGain(string text, int fc1, int fc2, double fallback)
    {
        var m = Regex.Match(text, $@"Fc\s+(?:{fc1}|{fc2})\s+Hz\s+Gain\s+(-?\d+(?:\.\d+)?)\s+dB", RegexOptions.IgnoreCase);
        return m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : fallback;
    }

    public static string SanitizeEqualizerApoDeviceSelector(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName)) return "";
        // Preserve exact Windows FriendlyName characters including parentheses e.g. Realtek(R) Audio; strip only CR/LF control chars!
        return Regex.Replace(rawName.Replace("\r", " ").Replace("\n", " "), @"\s+", " ").Trim();
    }

    public static (bool Changed, string UpdatedConfigText) UpsertEqualizerApoDeviceInclude(string existingConfigText, string fileName, string? targetDeviceName, string? fallbackDefaultDeviceName = null)
    {
        string existing = existingConfigText ?? "";
        string includePattern = $@"(?im)^\s*Include:\s*{Regex.Escape(fileName)}\s*$";
        bool hasInclude = Regex.IsMatch(existing, includePattern);
        string explicitSelector = SanitizeEqualizerApoDeviceSelector(targetDeviceName);

        if (!hasInclude)
        {
            string cleanSelector = !string.IsNullOrWhiteSpace(explicitSelector)
                ? explicitSelector
                : SanitizeEqualizerApoDeviceSelector(fallbackDefaultDeviceName);

            var block = new StringBuilder();
            if (existing.Length > 0 && !existing.EndsWith("\n")) block.AppendLine();
            if (existing.Length > 0) block.AppendLine();
            if (!string.IsNullOrWhiteSpace(cleanSelector))
                block.AppendLine($"Device: {cleanSelector}");
            block.AppendLine($"Include: {fileName}");
            if (!string.IsNullOrWhiteSpace(cleanSelector))
                block.AppendLine("Device: all");
            return (true, existing + block);
        }

        if (string.IsNullOrWhiteSpace(explicitSelector))
            return (false, existing);

        var lines = existing.Replace("\r\n", "\n").Split('\n').ToList();
        var incLineRx = new Regex($@"^\s*Include:\s*{Regex.Escape(fileName)}\s*$", RegexOptions.IgnoreCase);
        var scopedDeviceRx = new Regex(@"^\s*Device:\s*(?!all\s*$).+", RegexOptions.IgnoreCase);
        var anyDeviceRx = new Regex(@"^\s*Device:\s*.+", RegexOptions.IgnoreCase);

        bool changed = false;
        for (int i = 0; i < lines.Count; i++)
        {
            if (!incLineRx.IsMatch(lines[i])) continue;

            int prevIdx = i - 1;
            while (prevIdx >= 0 && string.IsNullOrWhiteSpace(lines[prevIdx])) prevIdx--;

            if (prevIdx >= 0 && scopedDeviceRx.IsMatch(lines[prevIdx]))
            {
                string desiredLine = $"Device: {explicitSelector}";
                if (!string.Equals(lines[prevIdx].Trim(), desiredLine, StringComparison.Ordinal))
                {
                    lines[prevIdx] = desiredLine;
                    changed = true;
                }

                int nextIdx = i + 1;
                while (nextIdx < lines.Count && string.IsNullOrWhiteSpace(lines[nextIdx])) nextIdx++;
                if (nextIdx >= lines.Count || !anyDeviceRx.IsMatch(lines[nextIdx]))
                {
                    lines.Insert(i + 1, "Device: all");
                    changed = true;
                    i++;
                }
            }
            else
            {
                lines[i] = $"Device: {explicitSelector}";
                lines.Insert(i + 1, $"Include: {fileName}");
                lines.Insert(i + 2, "Device: all");
                changed = true;
                i += 2;
            }
            break;
        }

        return changed ? (true, string.Join("\r\n", lines)) : (false, existing);
    }

    private static (bool Ok, string Error) EnsureEqualizerApoInclude(string fileName, string? targetDeviceName, bool isCapture)
    {
        if (!Directory.Exists(ApoConfigDir))
            return (false, "Parametric EQ / Mic DSP unavailable — Why: Equalizer APO is not installed on this PC yet. Steps: 1) Open System, Setup & Help → Companion Setup Hub, 2) Click 'Install' next to Equalizer APO, 3) Tick your headphones & microphone in Equalizer APO Configurator and reboot once.");
        try
        {
            string cfgPath = Path.Combine(ApoConfigDir, "config.txt");
            string existing = File.Exists(cfgPath) ? File.ReadAllText(cfgPath) : "";
            string? fallbackDefaultName = null;
            if (string.IsNullOrWhiteSpace(targetDeviceName))
            {
                try
                {
                    using var en = new MMDeviceEnumerator();
                    var defDev = en.GetDefaultAudioEndpoint(isCapture ? DataFlow.Capture : DataFlow.Render, isCapture ? Role.Communications : Role.Multimedia);
                    fallbackDefaultName = defDev.FriendlyName;
                }
                catch { }
            }

            var (changed, updatedText) = UpsertEqualizerApoDeviceInclude(existing, fileName, targetDeviceName, fallbackDefaultName);
            if (changed)
            {
                if (File.Exists(cfgPath) && !File.Exists(cfgPath + ".ucc.bak"))
                    File.Copy(cfgPath, cfgPath + ".ucc.bak", overwrite: false);
                File.WriteAllText(cfgPath, updatedText, new UTF8Encoding(false));
            }
            return (true, "");
        }
        catch (Exception ex)
        {
            return (false, $"Cannot write Equalizer APO config ({ex.Message}) — Why: Windows protects '{ApoConfigDir}' until Administrator access is granted once. Steps: Right-click UltimateControlCenter.exe → 'Run as administrator' once and apply EQ (or click Grant APO Access in PC Readiness Doctor).");
        }
    }

    public static string? GetBuiltInEqPresetText(string preset)
    {
        string hesuviLine = ShouldEmbedHesuviCinematicInsideEqFile() ? "Include: hesuvi-cinematic.txt\r\n" : "";
        return preset.ToLowerInvariant() switch
        {
            "neutral" => string.Join("\r\n", new[]
            {
                "# Built-in Neutral Reference Profile (Ultimate Control Center)",
                "Preamp: -6.0 dB",
                "Filter 1: ON LSC Fc 105 Hz Gain 6.0 dB Q 0.71",
                ""
            }) + hesuviLine,
            "cinematic" => string.Join("\r\n", new[]
            {
                "# Built-in Cinematic / Action-RPG Profile (Ultimate Control Center)",
                "Preamp: -6.8 dB",
                "Filter 1: ON LSC Fc 95 Hz Gain 6.5 dB Q 0.72",
                "Filter 2: ON PK Fc 210 Hz Gain -1.2 dB Q 1.30",
                "Filter 3: ON PK Fc 8200 Hz Gain -2.2 dB Q 2.50",
                "Filter 4: ON HSC Fc 11500 Hz Gain 1.5 dB Q 0.71",
                ""
            }) + hesuviLine,
            "natural" => string.Join("\r\n", new[]
            {
                "# Built-in Competitive FPS Footsteps Profile (Ultimate Control Center)",
                "Preamp: 0.0 dB",
                ""
            }) + hesuviLine,
            "racing" => string.Join("\r\n", new[]
            {
                "# Built-in Sim-Racing Profile (Ultimate Control Center)",
                "Preamp: -6.5 dB",
                "Filter 1: ON LSC Fc 95 Hz Gain 6.5 dB Q 0.75",
                "Filter 2: ON PK Fc 220 Hz Gain -1.5 dB Q 1.40",
                "Filter 3: ON PK Fc 3100 Hz Gain 2.0 dB Q 1.60",
                ""
            }) + hesuviLine,
            _ => null
        };
    }

    public static (string? Text, string FriendlyName) BuildSceneEqPresetContent(string? presetId, bool embedHesuviLine)
    {
        string id = (presetId ?? "").Trim().ToLowerInvariant();
        string hesuviSuffix = embedHesuviLine && id != "hires_flat" ? "Include: hesuvi-cinematic.txt\r\n" : "";

        return id switch
        {
            "competitive_footsteps" => (string.Join("\r\n", new[]
            {
                "# ScenePreset: competitive_footsteps (Ultimate Control Center)",
                "Preamp: -3.5 dB",
                "Filter 1: ON HPQ Fc 75 Hz Q 0.71",
                "Filter 2: ON LSC Fc 105 Hz Gain -3.5 dB Q 0.75",
                "Filter 3: ON PK Fc 220 Hz Gain -2.0 dB Q 1.40",
                "Filter 4: ON PK Fc 2200 Hz Gain 3.0 dB Q 1.35",
                "Filter 5: ON PK Fc 4500 Hz Gain 2.5 dB Q 1.50",
                "Filter 6: ON HSC Fc 11500 Hz Gain 1.0 dB Q 0.71",
                ""
            }) + hesuviSuffix, "Competitive Footsteps & Pinpoint Imaging"),

            "cinema_harman" => (string.Join("\r\n", new[]
            {
                "# ScenePreset: cinema_harman (Ultimate Control Center)",
                "Preamp: -6.5 dB",
                "Filter 1: ON LSC Fc 105 Hz Gain 6.0 dB Q 0.71",
                "Filter 2: ON PK Fc 210 Hz Gain -1.5 dB Q 1.30",
                "Filter 3: ON PK Fc 3200 Hz Gain 1.5 dB Q 1.40",
                "Filter 4: ON PK Fc 8200 Hz Gain -2.0 dB Q 2.50",
                "Filter 5: ON HSC Fc 11500 Hz Gain 1.8 dB Q 0.71",
                ""
            }) + hesuviSuffix, "Cinema Harman Over-Ear Target"),

            "hires_flat" => (string.Join("\r\n", new[]
            {
                "# ScenePreset: hires_flat (Ultimate Control Center - Bit-Pure Reference)",
                "Preamp: 0.0 dB",
                "Filter 1: ON LSC Fc 105 Hz Gain 0.0 dB Q 0.71",
                "Filter 2: ON PK Fc 210 Hz Gain 0.0 dB Q 1.30",
                "Filter 3: ON PK Fc 8200 Hz Gain 0.0 dB Q 2.50",
                "Filter 4: ON HSC Fc 11500 Hz Gain 0.0 dB Q 0.71",
                ""
            }), "Hi-Res Flat Studio Reference (0.0 dB)"),

            "night_dynamic" => (string.Join("\r\n", new[]
            {
                "# ScenePreset: night_dynamic (Ultimate Control Center - Late-Night Dialogue & Anti-Boom)",
                "Preamp: -3.5 dB",
                "Filter 1: ON HPQ Fc 65 Hz Q 0.71",
                "Filter 2: ON LSC Fc 105 Hz Gain -4.5 dB Q 0.72",
                "Filter 3: ON PK Fc 1400 Hz Gain 2.8 dB Q 1.10",
                "Filter 4: ON PK Fc 3000 Hz Gain 2.2 dB Q 1.30",
                "Filter 5: ON PK Fc 8200 Hz Gain -2.5 dB Q 2.00",
                "Filter 6: ON HSC Fc 11500 Hz Gain -1.5 dB Q 0.71",
                ""
            }) + hesuviSuffix, "Night Dynamic (Sub-Bass Tamed + Vocal Clarity)"),

            _ => (null, "")
        };
    }

    public object ApplySceneEqPreset(string presetId, string? targetDeviceName = null)
    {
        string id = (presetId ?? "").Trim().ToLowerInvariant();
        bool embedHesuvi = ShouldEmbedHesuviCinematicInsideEqFile();
        var (content, friendlyLabel) = BuildSceneEqPresetContent(id, embedHesuvi);
        if (content == null)
        {
            return new
            {
                ok = false,
                message = $"Unknown scene EQ preset '{presetId}'. Valid presets: competitive_footsteps, cinema_harman, hires_flat, night_dynamic."
            };
        }

        if (_watchers.IsNativeModeActive)
            _watchers.SetAutoGenreEqEnabled(false);

        var apoCheck = EnsureEqualizerApoInclude(Path.GetFileName(ActiveEqPath), targetDeviceName, isCapture: false);
        if (!apoCheck.Ok)
            return new { ok = false, message = apoCheck.Error };

        try
        {
            File.WriteAllText(ActiveEqPath, content, new UTF8Encoding(false));
            TryAutoDeduplicateHeSuViConfigOnDisk(preferUccCinematic: false);
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Could not write scene EQ preset: {ex.Message}" };
        }

        FlightRecorder.RecordEvent("Audio", "ApplySceneEqPreset", $"{id} ({friendlyLabel})");
        UnifiedChangeLedger.RecordChange("Headphone Scene EQ", Path.GetFileName(ActiveEqPath), "Prior EQ Curve", friendlyLabel);
        _runner.Log("Scene EQ", $"Applied Scene EQ -> {friendlyLabel} ({id})");
        LiveEventBus.Emit(
            category: "hardware_audio_display",
            title: $"Scene EQ: {friendlyLabel}",
            summary: $"Hot-reloaded Equalizer APO curve '{id}' (<10 ms, zero double convolution).",
            severity: "success",
            afterValue: id,
            refreshTargets: new[] { "audio" },
            jumpTarget: new LiveEventJumpTarget { Tab = "tab-audio", Label = "Audio Studio" },
            source: "Equalizer APO");

        return new
        {
            ok = true,
            presetId = id,
            label = friendlyLabel,
            eq = ParseHeadphoneEqState(),
            message = $"Applied '{friendlyLabel}' live via Equalizer APO!"
        };
    }

    /// <summary>
    /// Tool #17 — Audits all active Windows Render &amp; Capture audio endpoints to verify whether
    /// Equalizer APO's FX APO GUIDs are actively hooked, flagging newly plugged USB/Bluetooth headsets
    /// or default endpoints that are unhooked or affected by empty Win11 CompositeFX keys.
    /// </summary>
    public object GetEqualizerApoDeviceHookAudit()
    {
        bool apoDllInstalled = File.Exists(UniversalPlatformResolver.ResolveEqualizerApoDll());
        bool apoConfigExists = Directory.Exists(ApoConfigDir);
        bool apoInstalled = apoDllInstalled && apoConfigExists;
        string configuratorExe = UniversalPlatformResolver.ResolveEqualizerApoConfiguratorExe();
        string cfgFile = Path.Combine(ApoConfigDir, "config.txt");
        string cfgRaw = apoConfigExists && File.Exists(cfgFile) ? SafeReadText(cfgFile) : "";

        var hesuviStatus = ResolveEffectiveHeSuViStatus(cfgRaw);
        var usbBtHeadsetRx = new Regex(
            @"(?i)(usb|bluetooth|wireless|headset|headphone|kopfh|airpods|buds|arctis|nova|kraken|blackshark|barracuda|g\s*pro|g733|g535|g435|hyperx|cloud|corsair|void|virtuoso|hs80|sony|wh-1000|wf-1000|inzone|bose|sennheiser|epos|audeze|maxwell|astro|a50|a40|steelseries|jabra|fiio|topping|schiit|focusrite|scarlett|wave:\d|yeti|quadcast|fifine|rode|shure)",
            RegexOptions.Compiled);

        var endpoints = new List<object>();
        var unhookedAttention = new List<object>();
        int hookedRenderCount = 0;
        int hookedCaptureCount = 0;
        int renderTotal = 0;
        int captureTotal = 0;

        try
        {
            using var en = new MMDeviceEnumerator();
            string defRenderMulti = "", defRenderComms = "", defCapMulti = "", defCapComms = "";
            try { defRenderMulti = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).ID; } catch { }
            try { defRenderComms = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Communications).ID; } catch { }
            try { defCapMulti = en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia).ID; } catch { }
            try { defCapComms = en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications).ID; } catch { }

            foreach (var (flow, flowName, defMulti, defComms) in new[]
            {
                (DataFlow.Render, "Render", defRenderMulti, defRenderComms),
                (DataFlow.Capture, "Capture", defCapMulti, defCapComms)
            })
            {
                foreach (var dev in en.EnumerateAudioEndPoints(flow, DeviceState.Active))
                {
                    try
                    {
                        string id = dev.ID;
                        string name = GetCachedFriendlyName(dev);
                        bool isDefault = string.Equals(id, defMulti, StringComparison.OrdinalIgnoreCase);
                        bool isDefaultComms = string.Equals(id, defComms, StringComparison.OrdinalIgnoreCase);
                        bool isVirtual = NativeAudioRouterService.IsAnyVirtualDeviceName(name);
                        bool isHdmi = flow == DataFlow.Render && IsHdmiOrDisplayAudioName(name);
                        bool isUsbOrBt = !isVirtual && !isHdmi
                                      && !name.Contains("Realtek", StringComparison.OrdinalIgnoreCase)
                                      && usbBtHeadsetRx.IsMatch(name);

                        bool hooked = apoInstalled && IsEqualizerApoHookedOnDevice(flowName, id);
                        bool corruptEmptyComposite = apoInstalled && HasCorruptEmptyCompositeFx(flowName, id);

                        if (flow == DataFlow.Render)
                        {
                            renderTotal++;
                            if (hooked) hookedRenderCount++;
                        }
                        else
                        {
                            captureTotal++;
                            if (hooked) hookedCaptureCount++;
                        }

                        bool flaggedUnhooked = apoInstalled && !hooked && !isVirtual && !isHdmi
                                            && (isUsbOrBt || isDefault || isDefaultComms || corruptEmptyComposite);
                        string flagReason = !flaggedUnhooked ? ""
                            : corruptEmptyComposite ? "Windows 11 empty CompositeFX registry override is blocking Equalizer APO on this device."
                            : isUsbOrBt ? "Plugged-in USB / Bluetooth headset or mic is not hooked in Equalizer APO yet (EQ / HeSuVi / Mic DSP bypassed)."
                            : "Active Windows Default endpoint does not have Equalizer APO hooked.";

                        var item = new
                        {
                            id,
                            name,
                            flow = flowName,
                            isDefault,
                            isDefaultComms,
                            isVirtual,
                            isHdmiOrDisplay = isHdmi,
                            isUsbOrBluetoothHeadset = isUsbOrBt,
                            isHooked = hooked,
                            hasCorruptEmptyCompositeFx = corruptEmptyComposite,
                            flaggedUnhooked,
                            reason = flagReason
                        };

                        endpoints.Add(item);
                        if (flaggedUnhooked)
                            unhookedAttention.Add(item);
                    }
                    finally
                    {
                        try { dev.Dispose(); } catch { }
                    }
                }
            }
        }
        catch { }

        return new
        {
            ok = true,
            equalizerApoInstalled = apoInstalled,
            configuratorAvailable = File.Exists(configuratorExe),
            configuratorPath = File.Exists(configuratorExe) ? configuratorExe : "",
            renderTotal,
            captureTotal,
            hookedRenderCount,
            hookedCaptureCount,
            unhookedAttentionCount = unhookedAttention.Count,
            unhookedDevices = unhookedAttention,
            endpoints,
            availableScenePresets = new object[]
            {
                new { id = "competitive_footsteps", label = "Competitive Footsteps & Pinpoint Imaging" },
                new { id = "cinema_harman", label = "Cinema Harman Over-Ear Target" },
                new { id = "hires_flat", label = "Hi-Res Flat Studio Reference (0.0 dB)" },
                new { id = "night_dynamic", label = "Night Dynamic (Sub-Bass Tamed + Vocal Clarity)" }
            },
            hesuvi = new
            {
                mode = hesuviStatus.Mode,
                activeHrir = hesuviStatus.ActiveHrir,
                source = hesuviStatus.Source,
                nativeHesuviIncluded = hesuviStatus.NativeIncludedInConfig,
                uccHesuviIncluded = hesuviStatus.UccIncludedInConfig
            }
        };
    }

    public async Task<object> ApplyHeadphoneEqPresetOrCustomAsync(string preset, double? bassDb, double? mudDb, double? trebleDb, double? airDb, bool pauseAutoEq, string? targetDeviceName = null)
    {
        if (pauseAutoEq)
        {
            if (_watchers.IsNativeModeActive) _watchers.SetAutoGenreEqEnabled(false);
            await _runner.RunPsCommandAsync("Stop-ScheduledTask -TaskName 'GameTools-EQ-Auto' -ErrorAction SilentlyContinue; Get-CimInstance Win32_Process -Filter \"Name='powershell.exe'\" | Where-Object { $_.CommandLine -match 'EQ-Auto\\.ps1' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }", 8000);
        }
        else if (preset == "auto")
        {
            if (_watchers.IsNativeModeActive)
            {
                _watchers.SetAutoGenreEqEnabled(true);
                _runner.Log("Headphone EQ", "Re-enabled Native Automatic Genre EQ");
                return new { ok = true, message = "Native Automatic Genre EQ active." };
            }
            await _runner.RunPsCommandAsync("Start-ScheduledTask -TaskName 'GameTools-EQ-Auto' -ErrorAction SilentlyContinue", 8000);
            _runner.Log("Headphone EQ", "Re-enabled Automatic Genre EQ (GameTools-EQ-Auto)");
            return new { ok = true, message = "Automatic Genre EQ (GameTools-EQ-Auto) active." };
        }

        if (preset == "custom")
        {
            double b = Math.Clamp(bassDb ?? 6.5, -12, 12);
            double m = Math.Clamp(mudDb ?? -1.2, -12, 12);
            double t = Math.Clamp(trebleDb ?? -2.2, -12, 12);
            double a = Math.Clamp(airDb ?? 1.5, -12, 12);
            double maxPos = Math.Max(0, Math.Max(b, Math.Max(m, Math.Max(t, a))));
            double preamp = Math.Round(-(maxPos + 0.5), 1);

            var apoCheck = EnsureEqualizerApoInclude(Path.GetFileName(ActiveEqPath), targetDeviceName, isCapture: false);
            if (!apoCheck.Ok) return new { ok = false, message = apoCheck.Error };

            var sb = new StringBuilder();
            sb.AppendLine("# Custom User Parametric Profile (Ultimate Control Center)");
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Preamp: {preamp:F1} dB"));
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Filter 1: ON LSC Fc 95 Hz Gain {b:F1} dB Q 0.72"));
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Filter 2: ON PK Fc 210 Hz Gain {m:F1} dB Q 1.30"));
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Filter 3: ON PK Fc 8200 Hz Gain {t:F1} dB Q 2.50"));
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Filter 4: ON HSC Fc 11500 Hz Gain {a:F1} dB Q 0.71"));
            if (ShouldEmbedHesuviCinematicInsideEqFile()) sb.AppendLine("Include: hesuvi-cinematic.txt");
            try
            {
                File.WriteAllText(ActiveEqPath, sb.ToString(), new UTF8Encoding(false));
                TryAutoDeduplicateHeSuViConfigOnDisk(preferUccCinematic: false);
            }
            catch (Exception ex) { return new { ok = false, message = $"Could not write EQ file: {ex.Message}" }; }
            _runner.Log("Headphone EQ", $"Applied Custom 4-Band EQ (Bass {b:+0.0;-0.0} dB, Mid {m:+0.0;-0.0} dB, 8.2k {t:+0.0;-0.0} dB, Air {a:+0.0;-0.0} dB)");
            return new { ok = true, message = "Applied custom 4-band EQ live via Equalizer APO (scoped Device block in config.txt)." };
        }

        string srcTemplate = Path.Combine(ProcessRunner.GameToolsDir, "EQ", $"mmx330pro-{preset}.txt");
        string? content = File.Exists(srcTemplate) ? File.ReadAllText(srcTemplate) : GetBuiltInEqPresetText(preset);
        if (content != null)
        {
            var apoCheck = EnsureEqualizerApoInclude(Path.GetFileName(ActiveEqPath), targetDeviceName, isCapture: false);
            if (!apoCheck.Ok) return new { ok = false, message = apoCheck.Error };
            try
            {
                File.WriteAllText(ActiveEqPath, content, new UTF8Encoding(false));
                TryAutoDeduplicateHeSuViConfigOnDisk(preferUccCinematic: false);
            }
            catch (Exception ex) { return new { ok = false, message = $"Could not write EQ preset: {ex.Message}" }; }
            _runner.Log("Headphone EQ", $"Switched active curve -> {preset}");
            return new { ok = true, message = $"Switched EQ curve to '{preset}' via Equalizer APO." };
        }
        if (preset is "competitive_footsteps" or "cinema_harman" or "hires_flat" or "night_dynamic")
            return ApplySceneEqPreset(preset, targetDeviceName);
        return new { ok = false, message = $"Unknown EQ preset '{preset}'." };
    }

    public object ApplyHeSuViRoomAndMode(string mode, string hrirWav, int lfePercent = 45, string? targetDeviceName = null)
    {
        if (!Directory.Exists(HrirDir))
            return new { ok = false, message = "HeSuVi HRIR rooms are not installed — install Equalizer APO + HeSuVi from Companion Setup Hub first." };
        // mode: SurroundOnly | Full3D | Off
        string safeWav = Path.GetFileName(string.IsNullOrWhiteSpace(hrirWav) ? "atmos.wav" : hrirWav);
        if (!File.Exists(Path.Combine(HrirDir, safeWav))) safeWav = "atmos.wav";
        double lfeCoeff = Math.Round(Math.Clamp(lfePercent, 0, 100) / 100.0, 2);

        string body;
        if (mode.Equals("Off", StringComparison.OrdinalIgnoreCase))
        {
            body = string.Join("\r\n", new[]
            {
                "# GameTools HeSuVi Binaural Surround: OFF (clean ITU 5.1/7.1 -> 2.0 stereo downmix; 2.0 untouched)",
                "Stage: pre-mix",
                "If: inputChannelCount > 2",
                "  Copy: L=0.70*(L+0.707*C+0.707*SL+0.707*RL+0.40*SUB) R=0.70*(R+0.707*C+0.707*SR+0.707*RR+0.40*SUB) C=0.0 SUB=0.0 SL=0.0 SR=0.0 RL=0.0 RR=0.0",
                "EndIf:",
                "Stage: post-mix",
                "Channel: all",
                ""
            });
        }
        else if (mode.Equals("Full3D", StringComparison.OrdinalIgnoreCase))
        {
            body = string.Join("\r\n", new[]
            {
                $"# GameTools HeSuVi Binaural 7.1 Surround (Mode: Full3D -> {safeWav})",
                "Stage: pre-mix",
                "If: inputChannelCount > 2",
                "  Copy: L0=L R1=L SL0=SL SR1=SL RL0=RL RR1=RL C0=C R0=R L1=R SR0=SR SL1=SR RR0=RR RL1=RR C1=C SUB_KEEP=SUB",
                "  Channel: L0 R1 SL0 SR1 RL0 RR1 C0 R0 L1 SR0 SL1 RR0 RL1 C1",
                $"  Convolution: HeSuVi\\hrir\\{safeWav}",
                "  Channel: SUB_KEEP",
                "  Filter: ON LP Fc 115 Hz",
                string.Create(CultureInfo.InvariantCulture, $"  Copy: L=0.68*(L0+L1+SL0+SL1+RL0+RL1+C0)+{lfeCoeff:F2}*SUB_KEEP R=0.68*(R0+R1+SR0+SR1+RR0+RR1+C1)+{lfeCoeff:F2}*SUB_KEEP C=0.0 SUB=0.0 SL=0.0 SR=0.0 RL=0.0 RR=0.0"),
                "Else:",
                "  Copy: SLV=0.32*L+-0.32*R SRV=0.32*R+-0.32*L CV=0.30*L+0.30*R LV=0.78*L RV=0.78*R",
                "  Copy: L0=LV R1=LV SL0=SLV SR1=SLV RL0=0.7*SLV RR1=0.7*SLV C0=CV R0=RV L1=RV SR0=SRV SL1=SRV RR0=0.7*SRV RL1=0.7*SRV C1=CV",
                "  Channel: L0 R1 SL0 SR1 RL0 RR1 C0 R0 L1 SR0 SL1 RR0 RL1 C1",
                $"  Convolution: HeSuVi\\hrir\\{safeWav}",
                "  Copy: L=0.62*(L0+L1+SL0+SL1+RL0+RL1+C0) R=0.62*(R0+R1+SR0+SR1+RR0+RR1+C1)",
                "EndIf:",
                "Stage: post-mix",
                "Channel: all",
                ""
            });
        }
        else
        {
            body = string.Join("\r\n", new[]
            {
                $"# GameTools HeSuVi Binaural 7.1 Surround (Mode: SurroundOnly -> {safeWav}; 2.0 stereo bit-pure)",
                "Stage: pre-mix",
                "If: inputChannelCount > 2",
                "  Copy: L0=L R1=L SL0=SL SR1=SL RL0=RL RR1=RL C0=C R0=R L1=R SR0=SR SL1=SR RR0=RR RL1=RR C1=C SUB_KEEP=SUB",
                "  Channel: L0 R1 SL0 SR1 RL0 RR1 C0 R0 L1 SR0 SL1 RR0 RL1 C1",
                $"  Convolution: HeSuVi\\hrir\\{safeWav}",
                "  Channel: SUB_KEEP",
                "  Filter: ON LP Fc 115 Hz",
                string.Create(CultureInfo.InvariantCulture, $"  Copy: L=0.68*(L0+L1+SL0+SL1+RL0+RL1+C0)+{lfeCoeff:F2}*SUB_KEEP R=0.68*(R0+R1+SR0+SR1+RR0+RR1+C1)+{lfeCoeff:F2}*SUB_KEEP C=0.0 SUB=0.0 SL=0.0 SR=0.0 RL=0.0 RR=0.0"),
                "EndIf:",
                "Stage: post-mix",
                "Channel: all",
                ""
            });
        }

        var apoCheck = EnsureEqualizerApoInclude(Path.GetFileName(HesuviCinPath), targetDeviceName, isCapture: false);
        if (!apoCheck.Ok) return new { ok = false, message = apoCheck.Error };
        try
        {
            File.WriteAllText(HesuviCinPath, body, new UTF8Encoding(false));
            // Guarantee HeSuVi\hesuvi.txt and ActiveEqPath do not double-convolve alongside hesuvi-cinematic.txt!
            TryAutoDeduplicateHeSuViConfigOnDisk(preferUccCinematic: !mode.Equals("Off", StringComparison.OrdinalIgnoreCase));
            string eqDir = Path.Combine(ProcessRunner.GameToolsDir, "EQ");
            Directory.CreateDirectory(eqDir);
            File.WriteAllText(Path.Combine(eqDir, "hesuvi-mode.txt"), $"{mode}:{safeWav}", Encoding.ASCII);
        }
        catch (Exception ex) { return new { ok = false, message = $"Could not apply HeSuVi config: {ex.Message}" }; }
        _runner.Log("HeSuVi 3D", $"HeSuVi -> {mode} ({safeWav}, LFE {lfePercent}%)");
        return new { ok = true, message = $"Applied HeSuVi 3D Surround: {mode} using '{safeWav}' (LFE Bass {lfePercent}%)." };
    }

    // --- STUDIO MICROPHONE & RNNOISE AI DSP CUSTOMIZER + LIVE 4S VOICE LOOPBACK TEST ---
    private object ParseMicApoConfig()
    {
        if (!File.Exists(MicTxtPath))
            return new { rnnoiseEnabled = false, preampDb = 0.0, highPassHz = 85, highPassEnabled = true, mudCutDb = -1.5, presenceDb = 2.0 };

        string raw = File.ReadAllText(MicTxtPath);
        bool rnnoise = Regex.IsMatch(raw, @"(?m)^\s*VSTPlugin:\s*Library\s+""rnnoise_stereo\.dll""", RegexOptions.IgnoreCase);

        double preamp = -2.0;
        var mp = Regex.Match(raw, @"(?m)^Preamp:\s*(-?\d+(?:\.\d+)?)\s*dB", RegexOptions.IgnoreCase);
        if (mp.Success) double.TryParse(mp.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out preamp);

        bool hpOn = true;
        int hpHz = 85;
        var mhp = Regex.Match(raw, @"(?m)^Filter\s+1:\s*(ON|OFF)\s+HPQ\s+Fc\s+(\d+)\s+Hz", RegexOptions.IgnoreCase);
        if (mhp.Success)
        {
            hpOn = mhp.Groups[1].Value.Equals("ON", StringComparison.OrdinalIgnoreCase);
            int.TryParse(mhp.Groups[2].Value, out hpHz);
        }

        double mud = ExtractFilterGain(raw, 240, 240, -1.5);
        double pres = ExtractFilterGain(raw, 4500, 4500, 2.0);

        return new { rnnoiseEnabled = rnnoise, preampDb = preamp, highPassHz = hpHz, highPassEnabled = hpOn, mudCutDb = mud, presenceDb = pres };
    }

    public object UpdateMicDspConfig(bool rnnoiseEnabled, double preampDb, bool highPassEnabled, int highPassHz, double mudCutDb, double presenceDb, float? hardwareBoostDb, string? targetDeviceName = null)
    {
        double p = Math.Clamp(preampDb, -15, 15);
        int hp = Math.Clamp(highPassHz, 20, 200);
        double mud = Math.Clamp(mudCutDb, -12, 6);
        double pres = Math.Clamp(presenceDb, -6, 12);

        var apoCheck = EnsureEqualizerApoInclude(Path.GetFileName(MicTxtPath), targetDeviceName, isCapture: true);
        if (!apoCheck.Ok) return new { ok = false, message = apoCheck.Error };

        bool rnnoiseInstalled = File.Exists(Path.Combine(ApoVstDir, "rnnoise_stereo.dll"));
        string vstNote = "";
        if (rnnoiseEnabled && !rnnoiseInstalled)
            vstNote = " (Warning: rnnoise_stereo.dll not found in EqualizerAPO\\VSTPlugins — install RNNoise VST for AI noise suppression.)";

        var sb = new StringBuilder();
        sb.AppendLine("# Studio Broadcast Microphone Chain (Configured via Ultimate Control Center)");
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Preamp: {p:F1} dB"));
        sb.AppendLine($"Filter 1: {(highPassEnabled ? "ON" : "OFF")} HPQ Fc {hp} Hz Q 0.71");
        sb.AppendLine(rnnoiseEnabled && rnnoiseInstalled ? "VSTPlugin: Library \"rnnoise_stereo.dll\"" : "# VSTPlugin: Library \"rnnoise_stereo.dll\" (Bypassed)");
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Filter 2: ON PK Fc 240 Hz Gain {mud:F1} dB Q 1.40"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Filter 3: ON HSC Fc 4500 Hz Gain {pres:F1} dB Q 0.71"));

        try
        {
            File.WriteAllText(MicTxtPath, sb.ToString(), new UTF8Encoding(false));
            string eqDir = Path.Combine(ProcessRunner.GameToolsDir, "EQ");
            Directory.CreateDirectory(eqDir);
            File.WriteAllText(Path.Combine(eqDir, "mmx330pro-mic.txt"), sb.ToString(), new UTF8Encoding(false));
        }
        catch (Exception ex) { return new { ok = false, message = $"Could not write mic DSP config: {ex.Message}" }; }

        float? appliedBoost = null;
        if (hardwareBoostDb.HasValue)
        {
            appliedBoost = TryGetOrSetMicHardwareBoostDb(Math.Clamp(hardwareBoostDb.Value, 0f, 30f), targetDeviceName);
            _cachedMicBoostDb = appliedBoost;
            _lastMicBoostUtc = DateTime.UtcNow;
        }

        _runner.Log("Studio Mic", $"RNNoise={(rnnoiseEnabled && rnnoiseInstalled ? "ON" : "OFF")}, Preamp={p:+0.0;-0.0}dB, HPF={hp}Hz, Presence={pres:+0.0;-0.0}dB, HWBoost={appliedBoost}");
        return new
        {
            ok = true,
            rnnoiseInstalled,
            message = $"Studio Mic DSP hot-reloaded (<10 ms): RNNoise AI = {(rnnoiseEnabled && rnnoiseInstalled ? "ON" : "OFF")}, Preamp = {p:F1} dB, HPF = {hp} Hz, Presence = {pres:+0.0;-0.0} dB.{vstNote}"
        };
    }

    private static float MeasureBufferPeak(byte[] buf, int recorded, WaveFormat fmt)
    {
        float max = 0f;
        bool isFloat = fmt.Encoding == WaveFormatEncoding.IeeeFloat
            || (fmt is WaveFormatExtensible ext && ext.SubFormat == new Guid("00000003-0000-0010-8000-00aa00389b71"));

        if (isFloat && fmt.BitsPerSample == 32)
        {
            for (int i = 0; i <= recorded - 4; i += 4)
            {
                float s = Math.Abs(BitConverter.ToSingle(buf, i));
                if (s > max) max = s;
            }
        }
        else if (fmt.BitsPerSample == 16)
        {
            for (int i = 0; i <= recorded - 2; i += 2)
            {
                float s = Math.Abs(BitConverter.ToInt16(buf, i)) / 32768f;
                if (s > max) max = s;
            }
        }
        else if (fmt.BitsPerSample == 24)
        {
            for (int i = 0; i <= recorded - 3; i += 3)
            {
                int val = (buf[i + 2] << 16) | (buf[i + 1] << 8) | buf[i];
                if ((val & 0x800000) != 0) val |= unchecked((int)0xFF000000);
                float s = Math.Abs(val) / 8388608f;
                if (s > max) max = s;
            }
        }
        else if (fmt.BitsPerSample == 32)
        {
            for (int i = 0; i <= recorded - 4; i += 4)
            {
                float s = Math.Abs(BitConverter.ToInt32(buf, i) / 2147483648f);
                if (s > max) max = s;
            }
        }
        return max;
    }

    public async Task<object> RunFourSecondMicLoopbackTestAsync(string? captureDeviceId = null, string? playbackDeviceId = null)
    {
        if (_loopbackRunning)
            return new { ok = false, message = "A voice loopback test is already in progress." };

        _loopbackRunning = true;
        try
        {
            string wavPath = Path.Combine(ProcessRunner.GameToolsDir, "backups", "control_center_voice_test.wav");
            Directory.CreateDirectory(Path.GetDirectoryName(wavPath)!);

            float maxPeak = 0f;
            string micName = "", outName = "";
            await Task.Run(async () =>
            {
                using var en = new MMDeviceEnumerator();
                MMDevice? mic = null;
                if (!string.IsNullOrWhiteSpace(captureDeviceId))
                    try { mic = en.GetDevice(captureDeviceId); } catch { }
                mic ??= en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
                micName = mic.FriendlyName;
                try { mic.AudioEndpointVolume.Mute = false; } catch { }

#pragma warning disable CS0618
                using var cap = new WasapiCapture(mic);
#pragma warning restore CS0618
                using (var writer = new WaveFileWriter(wavPath, cap.WaveFormat))
                {
                    cap.DataAvailable += (_, e) =>
                    {
                        if (e.BytesRecorded <= 0) return;
                        writer.Write(e.Buffer, 0, e.BytesRecorded);
                        float p = MeasureBufferPeak(e.Buffer, e.BytesRecorded, cap.WaveFormat);
                        if (p > maxPeak) maxPeak = p;
                    };
                    cap.StartRecording();
                    await Task.Delay(3800);
                    cap.StopRecording();
                    await Task.Delay(150);
                }

                MMDevice? spk = null;
                if (!string.IsNullOrWhiteSpace(playbackDeviceId))
                    try { spk = en.GetDevice(playbackDeviceId); } catch { }
                spk ??= en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                outName = spk.FriendlyName;

                using var reader = new AudioFileReader(wavPath);
#pragma warning disable CS0618
                using var outDev = new WasapiOut(spk, AudioClientShareMode.Shared, false, 45);
#pragma warning restore CS0618
                outDev.Init(reader);
                outDev.Play();
                while (outDev.PlaybackState == PlaybackState.Playing)
                    await Task.Delay(100);
            });

            double dbfs = maxPeak > 0.00001f ? Math.Round(20.0 * Math.Log10(maxPeak), 1) : -90.0;
            bool loud = maxPeak >= 0.06f;
            _runner.Log("Mic Test", $"4s Voice Loopback ({micName} -> {outName}) Peak: {dbfs} dBFS");
            return new
            {
                ok = true,
                peakDbfs = dbfs,
                loudAndClear = loud,
                micName,
                playbackName = outName,
                wavPath,
                message = loud
                    ? $"Voice captured LOUD & CLEAR on '{micName}' (Peak {dbfs} dBFS) and played back on '{outName}'!"
                    : $"Recorded '{micName}' & played back on '{outName}' (Peak {dbfs} dBFS — speak during the 4s test or raise mic gain/boost)."
            };
        }
        catch (Exception ex)
        {
            _runner.Log("Mic Test", "Loopback Error", ex.Message, true);
            return new { ok = false, message = ex.Message };
        }
        finally
        {
            _loopbackRunning = false;
        }
    }

    // CoreAudio IDeviceTopology Hardware Analog Preamp Boost (+0 / +10 / +20 / +30 dB)
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevEnum
    {
        int EnumAudioEndpoints(int flow, int mask, out IntPtr c);
        int GetDefaultAudioEndpoint(int flow, int role, out IMMDev dev);
        int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDev dev);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDev { [PreserveSig] int Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o); }
    [ComImport, Guid("2A07407E-6497-4A18-9787-32F79BD0D98F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceTopology
    {
        int GetConnectorCount(out uint count);
        int GetConnector(uint index, out IConnector conn);
        int GetSubunitCount(out uint count);
        int GetSubunit(uint index, out IPart part);
    }
    [ComImport, Guid("9C2C4058-23F5-41DE-877A-DF3AF236A09E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IConnector
    {
        int GetType(out int t);
        int GetDataFlow(out int f);
        int ConnectTo(IConnector c);
        int Disconnect();
        int IsConnected(out bool b);
        int GetConnectedTo(out IConnector c);
        int GetConnectorIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
        int GetDeviceIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string devId);
    }
    [ComImport, Guid("AE2DE0E4-5BCA-4F2D-AA46-5D13F8FDB3A9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPart
    {
        int GetName([MarshalAs(UnmanagedType.LPWStr)] out string n);
        int GetLocalId(out uint id);
        int GetGlobalId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        int GetPartType(out int t);
        int GetSubType(out Guid g);
        int GetControlInterfaceCount(out uint c);
        int GetControlInterface(uint i, out IntPtr ci);
        int EnumPartsIncoming(out IntPtr pl);
        int EnumPartsOutgoing(out IntPtr pl);
        int GetTopologyObject(out IDeviceTopology to);
        [PreserveSig] int Activate(uint clsCtx, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IAudioVolumeLevel obj);
    }
    [ComImport, Guid("7FB7B48F-531D-44A2-BCB3-5AD5A134B3DC"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioVolumeLevel
    {
        int GetChannelCount(out uint c);
        int GetLevelRange(uint ch, out float minDb, out float maxDb, out float step);
        int GetLevel(uint ch, out float levelDb);
        int SetLevel(uint ch, float levelDb, ref Guid ctx);
        int SetLevelUniform(float levelDb, ref Guid ctx);
    }

    private static float? TryGetOrSetMicHardwareBoostDb(float? setDb, string? targetDeviceName = null)
    {
        try
        {
            Type? t = Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"));
            if (t == null) return null;
            var en = (IMMDevEnum)Activator.CreateInstance(t)!;
            IMMDev? dev = null;
            if (!string.IsNullOrWhiteSpace(targetDeviceName))
            {
                try
                {
                    using var naEn = new MMDeviceEnumerator();
                    var matched = naEn.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active)
                        .FirstOrDefault(d => d.FriendlyName.Contains(targetDeviceName.Trim(), StringComparison.OrdinalIgnoreCase));
                    if (matched != null) en.GetDevice(matched.ID, out dev);
                }
                catch { }
            }
            if (dev == null) en.GetDefaultAudioEndpoint(1, 0, out dev);
            Guid iidTopo = new("2A07407E-6497-4A18-9787-32F79BD0D98F");
            if (dev.Activate(ref iidTopo, 23, IntPtr.Zero, out var topoObj) != 0 || topoObj == null) return null;
            var topo = (IDeviceTopology)topoObj;
            topo.GetConnector(0, out var conn);
            conn.GetDeviceIdConnectedTo(out string hwDevId);
            if (string.IsNullOrEmpty(hwDevId)) return null;
            en.GetDevice(hwDevId, out var hwDev);
            if (hwDev.Activate(ref iidTopo, 23, IntPtr.Zero, out var hwTopoObj) != 0 || hwTopoObj == null) return null;
            var hwTopo = (IDeviceTopology)hwTopoObj;
            hwTopo.GetSubunitCount(out uint subCount);
            Guid iidVol = new("7FB7B48F-531D-44A2-BCB3-5AD5A134B3DC");
            for (uint i = 0; i < subCount; i++)
            {
                hwTopo.GetSubunit(i, out var part);
                if (part != null && part.Activate(23, ref iidVol, out var avl) == 0 && avl != null)
                {
                    avl.GetLevelRange(0, out float min, out float max, out _);
                    if (min >= 0f && max >= 20f)
                    {
                        if (setDb.HasValue)
                        {
                            Guid empty = Guid.Empty;
                            avl.SetLevelUniform(setDb.Value, ref empty);
                        }
                        avl.GetLevel(0, out float cur);
                        return (float)Math.Round(cur, 1);
                    }
                }
            }
        }
        catch { }
        return null;
    }

    // Realtek RtCOM64.dll IPropSet20179 MultiStream Self-Healing (separates Front Case Logitech Speakers from Rear MMX 330 PRO without Admin!)
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibrary(string lpFileName);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int RtDllGetClassObjectDel(ref Guid clsid, ref Guid iid, out IntPtr ppv);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int RtCreateInstanceDel(IntPtr thisPtr, IntPtr pUnkOuter, ref Guid riid, out IntPtr ppv);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int RtQueryInterfaceDel(IntPtr thisPtr, ref Guid riid, out IntPtr ppv);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint RtReleaseDel(IntPtr thisPtr);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int RtInitDel(IntPtr thisPtr, out uint res);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int RtGetPBMultistreamDel(IntPtr thisPtr, out uint enabled);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int RtSetPBMultistreamDel(IntPtr thisPtr, uint enabled);

    private static T GetComVtableSlot<T>(IntPtr comObj, int index) where T : Delegate
    {
        IntPtr vtbl = Marshal.ReadIntPtr(comObj);
        IntPtr fn = Marshal.ReadIntPtr(vtbl, index * IntPtr.Size);
        return Marshal.GetDelegateForFunctionPointer<T>(fn);
    }

    public bool EnsureRealtekMultiStreamEnabled(bool force = false, bool inspectOnly = false)
    {
        if (PcProfileManager.PortableIsolatedMode || !File.Exists(OwnerMicTxtPath))
            return false;
        lock (_multiStreamLock)
        {
            if (!force && (DateTime.UtcNow - _lastMultiStreamCheckUtc).TotalSeconds < 30)
                return _lastMultiStreamActive;

            _lastMultiStreamCheckUtc = DateTime.UtcNow;
            try
            {
                string repo = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"DriverStore\FileRepository");
                if (!Directory.Exists(repo)) return _lastMultiStreamActive;
                string? dllPath = Directory.GetDirectories(repo, "realtekservice.inf_*")
                    .OrderByDescending(Directory.GetLastWriteTimeUtc)
                    .Select(d => Path.Combine(d, "RtCOM64.dll"))
                    .FirstOrDefault(File.Exists);
                if (string.IsNullOrEmpty(dllPath))
                {
                    _realtekDriverAvailable = false;
                    _lastMultiStreamActive = false;
                    return false;
                }
                _realtekDriverAvailable = true;

                IntPtr hMod = LoadLibrary(dllPath);
                if (hMod == IntPtr.Zero) return _lastMultiStreamActive;
                IntPtr pGetCls = GetProcAddress(hMod, "DllGetClassObject");
                if (pGetCls == IntPtr.Zero) return _lastMultiStreamActive;

                var getCls = Marshal.GetDelegateForFunctionPointer<RtDllGetClassObjectDel>(pGetCls);
                Guid clsidPropSet = new("c6606ca5-2108-4caf-8e52-1953f2dbf716");
                Guid iidClassFactory = new("00000001-0000-0000-C000-000000000046");
                Guid iidPropSet = new("cf743829-4c33-457d-82cb-a00de3308cd5");
                Guid iid20179 = new("88d64301-7aca-4950-a7f2-876cbaa5db87");

                if (getCls(ref clsidPropSet, ref iidClassFactory, out IntPtr pFactory) != 0 || pFactory == IntPtr.Zero)
                    return _lastMultiStreamActive;

                IntPtr pPropSet = IntPtr.Zero, p20179 = IntPtr.Zero;
                try
                {
                    if (GetComVtableSlot<RtCreateInstanceDel>(pFactory, 3)(pFactory, IntPtr.Zero, ref iidPropSet, out pPropSet) != 0 || pPropSet == IntPtr.Zero)
                        return _lastMultiStreamActive;

                    GetComVtableSlot<RtInitDel>(pPropSet, 8)(pPropSet, out _);
                    if (GetComVtableSlot<RtQueryInterfaceDel>(pPropSet, 0)(pPropSet, ref iid20179, out p20179) != 0 || p20179 == IntPtr.Zero)
                        return _lastMultiStreamActive;

                    GetComVtableSlot<RtGetPBMultistreamDel>(p20179, 7)(p20179, out uint cur);
                    if (cur != 0)
                    {
                        _lastMultiStreamActive = true;
                        return true;
                    }

                    _lastMultiStreamActive = false;
                    if (inspectOnly) return false;

                    // Self-heal: turn on PBMultistream = 1 so Front Case Logitech Speakers immediately appear as an independent endpoint!
                    if (GetComVtableSlot<RtSetPBMultistreamDel>(p20179, 8)(p20179, 1) == 0)
                    {
                        _lastMultiStreamActive = true;
                        // Preserve the user's volume and mute choices on every endpoint.
                        _runner.Log("Realtek MultiStream", "Auto-healed Realtek PBMultistream=1 (Front Logitech Speakers unlocked independently from Rear MMX 330 PRO)");
                        return true;
                    }
                }
                finally
                {
                    if (p20179 != IntPtr.Zero) GetComVtableSlot<RtReleaseDel>(p20179, 2)(p20179);
                    if (pPropSet != IntPtr.Zero) GetComVtableSlot<RtReleaseDel>(pPropSet, 2)(pPropSet);
                    if (pFactory != IntPtr.Zero) GetComVtableSlot<RtReleaseDel>(pFactory, 2)(pFactory);
                }
            }
            catch { }
            return _lastMultiStreamActive;
        }
    }

    // =========================================================================
    // GLOBAL KEYBOARD VOLUME WHEEL (VOICE/SOUND ONLY) & 4 MEDIA KEYS EVERYWHERE
    // =========================================================================
    private readonly Lock _volSubLock = new();
    private MMDevice? _subscribedDefaultDev;
    private string _subscribedDefaultId = "";
    private float _lastObservedDefaultVol = -1f;
    private bool _lastObservedDefaultMute;
    private long _lastCoreAudioNotifyTick;
    private long _suppressSyntheticVkUntilTick;

    // Live Jukebox & hardware key telemetry
    private volatile bool _jukeboxActive;
    private volatile bool _jukeboxPlaying;
    private volatile bool _uccOnMusicTab;
    private string _jukeboxTrackTitle = "";
    private sealed record MediaControl(string Id,string Action,string Owner,long Sent);
    private readonly Lock _mediaQueueGate=new();
    private readonly List<MediaControl> _pendingJukeboxCommands = [];
    private string _musicOwner="";
    private void QueueMusicCommand(string action)
    {
        lock(_mediaQueueGate)
        {
            if (_pendingJukeboxCommands.Count>=12)_pendingJukeboxCommands.RemoveAt(0);
            _pendingJukeboxCommands.Add(new(Guid.NewGuid().ToString("N"),action,_musicOwner,Environment.TickCount64));
        }
        // The WebView notification only wakes the reader. A repeated response is
        // recognizable by ID until the player acknowledges it on the next poll.
        try { _jukeboxWebViewDispatcher?.Invoke(action); } catch { }
    }

    private string _lastMediaKey = "";
    private string _lastMediaSource = "";
    private string _lastMediaTarget = "Ready";
    private DateTime _lastMediaKeyUtc = DateTime.MinValue;
    private long _wheelEvents;
    private long _muteEvents;
    private long _prevEvents;
    private long _playStopEvents;
    private long _nextEvents;
    private int _audioCycleIdx;
    private readonly Lock _keyLogLock = new();
    private readonly LinkedList<object> _recentKeyEvents = new();

    private void RecordKeyEventLog(string rawKey, string source, string mappedAction, string target)
    {
        _lastMediaTarget = target;
        lock (_keyLogLock)
        {
            _recentKeyEvents.AddFirst(new
            {
                time = DateTime.Now.ToString("HH:mm:ss.fff"),
                key = rawKey,
                source,
                mappedAction,
                target
            });
            while (_recentKeyEvents.Count > 25) _recentKeyEvents.RemoveLast();
        }
    }

    public void ClearKeyboardMediaEventLog()
    {
        lock (_keyLogLock) _recentKeyEvents.Clear();
    }

    private List<string>? _cachedMediaKeyboards;
    private bool _cachedHasRazerKeyboard;
    private bool _cachedHasLogitechKeyboard;
    private DateTime _lastKbScanUtc = DateTime.MinValue;

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    public object UpdateJukeboxLiveState(bool active,bool playing,string? trackTitle,bool onMusicTab,
        string owner="",string[]? receipt=null)
    {
        lock(_mediaQueueGate)
        {
            _jukeboxActive=active;
            _jukeboxPlaying=active && playing;
            _jukeboxTrackTitle=trackTitle??"";
            _uccOnMusicTab=onMusicTab;
            _musicOwner=owner;
            _pendingJukeboxCommands.RemoveAll(c=>c.Owner!=owner || Environment.TickCount64-c.Sent>5000 ||
                receipt!=null && receipt.Contains(c.Id));
            return new {ok=true,pendingCommands=_pendingJukeboxCommands.ToArray(),music=CinemaAndSystemService.MusicState()};
        }
    }

    private volatile bool _audioDisposed;
    private long _lastVolSubCheckTick;
    private readonly Lock _notifySyncLock = new();
    private string _pendingNotifyDefId = "";
    private float _pendingNotifyDelta;
    private bool? _pendingNotifyMute;
    private bool _pendingNotifyAllPhys;
    private int _notifyWorkerActive;
    private int _pendingWheelSteps;
    private string _pendingWheelSource = "";
    private int _wheelWorkerActive;

    public void EnsureDefaultVolumeSubscription(bool forceRebind = false)
    {
        if (_audioDisposed) return;
        long nowTick = Environment.TickCount64;
        if (!forceRebind && _subscribedDefaultDev != null && (nowTick - Interlocked.Read(ref _lastVolSubCheckTick)) < 3000)
            return;

        MMDevice? def = null;
        string defId = "";
        float initVol = -1f;
        bool initMute = false;
        try
        {
            using var en = new MMDeviceEnumerator();
            try { def = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia); } catch { }
            if (def == null) return;
            defId = def.ID;
            initVol = def.AudioEndpointVolume.MasterVolumeLevelScalar;
            initMute = def.AudioEndpointVolume.Mute;
            Interlocked.Exchange(ref _lastVolSubCheckTick, nowTick);
        }
        catch
        {
            try { def?.Dispose(); } catch { }
            return;
        }

        if (_audioDisposed)
        {
            try { def.Dispose(); } catch { }
            return;
        }

        MMDevice? oldDev = null;
        lock (_volSubLock)
        {
            if (_audioDisposed || (!forceRebind && _subscribedDefaultDev != null &&
                string.Equals(_subscribedDefaultId, defId, StringComparison.OrdinalIgnoreCase)))
            {
                try { def.Dispose(); } catch { }
                return;
            }
            oldDev = _subscribedDefaultDev;
            _subscribedDefaultDev = def;
            _subscribedDefaultId = defId;
            _lastObservedDefaultVol = initVol;
            _lastObservedDefaultMute = initMute;
        }

        // Unsubscribe & dispose old CoreAudio device strictly OUTSIDE _volSubLock to eliminate AB-BA deadlock
        // with OnDefaultVolumeNotification (which fires on CoreAudio's RPC callback thread and acquires _volSubLock)!
        if (oldDev != null)
        {
            try { oldDev.AudioEndpointVolume.OnVolumeNotification -= OnDefaultVolumeNotification; } catch { }
            try { oldDev.Dispose(); } catch { }
        }

        bool stillCurrent;
        lock (_volSubLock) { stillCurrent = !_audioDisposed && ReferenceEquals(_subscribedDefaultDev, def); }
        if (stillCurrent)
        {
            try { def.AudioEndpointVolume.OnVolumeNotification += OnDefaultVolumeNotification; } catch { }
        }
    }

    private void OnDefaultVolumeNotification(AudioVolumeNotificationData data)
    {
        if (_audioDisposed) return;
        try
        {
            Interlocked.Exchange(ref _lastCoreAudioNotifyTick, Environment.TickCount64);
            string defId;
            float delta;
            bool muteChanged;
            lock (_volSubLock)
            {
                defId = _subscribedDefaultId;
                delta = _lastObservedDefaultVol >= 0f ? (data.MasterVolume - _lastObservedDefaultVol) : 0f;
                muteChanged = data.Muted != _lastObservedDefaultMute;
                _lastObservedDefaultVol = data.MasterVolume;
                _lastObservedDefaultMute = data.Muted;
            }

            if (Math.Abs(delta) < 0.002f && !muteChanged) return;

            var cfg = _watchers.GetKeyboardMediaConfigSnapshot();
            if (!cfg.Enabled) return;

            bool syncWheel = cfg.SyncVolumeWheelAcrossActiveOutputs
                && (_router?.IsVolumeSyncEnabled ?? true)
                && (cfg.WheelTargetMode is "SyncedActiveOutputs" or "AllPhysicalOutputs");
            bool syncAllPhys = cfg.WheelTargetMode == "AllPhysicalOutputs";
            bool syncMute = cfg.MuteAction is "GlobalMuteAll" or "DeafenAudioAndMic";

            float? applyDelta = (syncWheel && Math.Abs(delta) >= 0.002f) ? delta : null;
            bool? applyMute = (syncMute && muteChanged) ? data.Muted : null;
            if (applyDelta.HasValue || applyMute.HasValue)
            {
                // CRITICAL CoreAudio rule: NEVER call IMMDeviceEnumerator / IAudioEndpointVolume / Marshal.ReleaseComObject
                // synchronously inside IAudioEndpointVolumeCallback::OnNotify (causes hard MMDevApi re-entrancy deadlock!).
                // Coalesce deltas and offload to a single MTA background worker.
                lock (_notifySyncLock)
                {
                    _pendingNotifyDefId = defId;
                    if (applyDelta.HasValue) _pendingNotifyDelta += applyDelta.Value;
                    if (applyMute.HasValue) _pendingNotifyMute = applyMute.Value;
                    _pendingNotifyAllPhys = syncAllPhys;
                }
                if (Interlocked.CompareExchange(ref _notifyWorkerActive, 1, 0) == 0)
                {
                    _ = Task.Run(DrainDeferredVolumeSyncLoop);
                }
            }
        }
        catch { }
    }

    private void DrainDeferredVolumeSyncLoop()
    {
        try
        {
            while (!_audioDisposed)
            {
                string defId;
                float delta;
                bool? mute;
                bool allPhys;
                lock (_notifySyncLock)
                {
                    defId = _pendingNotifyDefId;
                    delta = _pendingNotifyDelta;
                    mute = _pendingNotifyMute;
                    allPhys = _pendingNotifyAllPhys;
                    _pendingNotifyDelta = 0f;
                    _pendingNotifyMute = null;
                }
                if (Math.Abs(delta) < 0.001f && !mute.HasValue) break;
                SyncSecondaryPhysicalEndpoints(defId, Math.Abs(delta) >= 0.001f ? delta : null, mute, skipRouterMirrorsForDelta: true, allPhysical: allPhys);
            }
        }
        catch { }
        finally
        {
            Interlocked.Exchange(ref _notifyWorkerActive, 0);
            bool hasMore;
            lock (_notifySyncLock) { hasMore = !_audioDisposed && (Math.Abs(_pendingNotifyDelta) >= 0.001f || _pendingNotifyMute.HasValue); }
            if (hasMore && Interlocked.CompareExchange(ref _notifyWorkerActive, 1, 0) == 0)
                _ = Task.Run(DrainDeferredVolumeSyncLoop);
        }
    }

    private void SyncSecondaryPhysicalEndpoints(string defaultId, float? volumeDelta, bool? forceMuteState, bool skipRouterMirrorsForDelta, bool allPhysical = false)
    {
        try
        {
            var (_, routerTargets) = _router.GetActiveOutputDeviceIds();
            var routerSet = new HashSet<string>(routerTargets ?? new List<string>(), StringComparer.OrdinalIgnoreCase);

            using var en = new MMDeviceEnumerator();
            string commsId = "";
            try { using var cm = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Communications); commsId = cm.ID; } catch { }
            bool hasOwnerMmxEq = File.Exists(OwnerMicTxtPath);

            foreach (var dev in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                try
                {
                    if (string.Equals(dev.ID, defaultId, StringComparison.OrdinalIgnoreCase)) continue;
                    string name = GetCachedFriendlyName(dev);
                    if (NativeAudioRouterService.IsAnyVirtualDeviceName(name)) continue;

                    // Global Mute ("volume turn off") applies to ALL active physical outputs so sound never leaks from another jack
                    if (forceMuteState.HasValue)
                    {
                        if (dev.AudioEndpointVolume.Mute != forceMuteState.Value)
                            dev.AudioEndpointVolume.Mute = forceMuteState.Value;
                    }

                    if (volumeDelta.HasValue && Math.Abs(volumeDelta.Value) >= 0.001f)
                    {
                        bool inRouter = routerSet.Contains(dev.ID);
                        if (inRouter && skipRouterMirrorsForDelta) continue; // NativeAudioRouter already stepped this target

                        bool isCommsDefault = string.Equals(dev.ID, commsId, StringComparison.OrdinalIgnoreCase);
                        bool isRealtekPair = name.Contains("Realtek", StringComparison.OrdinalIgnoreCase);
                        bool isUsbHeadset = hasOwnerMmxEq && name.Contains("Razer", StringComparison.OrdinalIgnoreCase);
                        float peak = 0f;
                        try { peak = dev.AudioMeterInformation.MasterPeakValue; } catch { }
                        bool isPlayingAudio = peak > 0.0006f;

                        if (allPhysical || isCommsDefault || isRealtekPair || isUsbHeadset || inRouter || isPlayingAudio)
                        {
                            float cur = dev.AudioEndpointVolume.MasterVolumeLevelScalar;
                            float next = Math.Clamp(cur + volumeDelta.Value, 0f, 1f);
                            if (Math.Abs(next - cur) >= 0.001f)
                                dev.AudioEndpointVolume.MasterVolumeLevelScalar = next;
                        }
                    }
                }
                catch { }
                finally { try { dev.Dispose(); } catch { } }
            }
        }
        catch { }
    }

    public void HandleGlobalHardwareMediaOrVolumeKey(string action, string source)
    {
        if (string.IsNullOrWhiteSpace(action)) return;
        if (source == "VK" && Environment.TickCount64 < Interlocked.Read(ref _suppressSyntheticVkUntilTick))
            return;

        _lastMediaKey = action;
        _lastMediaSource = source;
        _lastMediaKeyUtc = DateTime.UtcNow;

        var cfg = _watchers.GetKeyboardMediaConfigSnapshot();
        switch (action)
        {
            case "VolumeUp":
            case "VolumeDown":
                Interlocked.Increment(ref _wheelEvents);
                if (source == "TEST")
                {
                    _ = Task.Run(() => HandleVolumeWheelFallbackAndSyncAsync(action == "VolumeUp", source, true));
                }
                else
                {
                    // Coalesce rapid keyboard volume wheel notches into a single-flight worker instead of
                    // spawning dozens of concurrent ThreadPool tasks hitting CoreAudio simultaneously!
                    Interlocked.Add(ref _pendingWheelSteps, action == "VolumeUp" ? 1 : -1);
                    _pendingWheelSource = source;
                    if (Interlocked.CompareExchange(ref _wheelWorkerActive, 1, 0) == 0)
                    {
                        _ = Task.Run(DrainCoalescedVolumeWheelAsync);
                    }
                }
                return;

            case "VolumeMute":
                Interlocked.Increment(ref _muteEvents);
                _ = Task.Run(() => ExecuteConfigurableButtonActionAsync("VolumeMute", source, cfg.MuteAction, source == "TEST"));
                return;

            case "MediaPrev":
                Interlocked.Increment(ref _prevEvents);
                _ = Task.Run(() => ExecuteConfigurableButtonActionAsync("MediaPrev", source, cfg.PrevAction, source == "TEST"));
                return;

            case "MediaPlayPause":
                Interlocked.Increment(ref _playStopEvents);
                _ = Task.Run(() => ExecuteConfigurableButtonActionAsync("MediaPlayPause", source, cfg.PlayPauseAction, source == "TEST"));
                return;

            case "MediaStop":
                Interlocked.Increment(ref _playStopEvents);
                _ = Task.Run(() => ExecuteConfigurableButtonActionAsync("MediaStop", source, cfg.StopAction, source == "TEST"));
                return;

            case "MediaNext":
                Interlocked.Increment(ref _nextEvents);
                _ = Task.Run(() => ExecuteConfigurableButtonActionAsync("MediaNext", source, cfg.NextAction, source == "TEST"));
                return;
        }
    }

    private async Task DrainCoalescedVolumeWheelAsync()
    {
        try
        {
            while (!_audioDisposed)
            {
                int steps = Interlocked.Exchange(ref _pendingWheelSteps, 0);
                if (steps == 0) break;
                bool isUp = steps > 0;
                int count = Math.Clamp(Math.Abs(steps), 1, 10);
                string src = _pendingWheelSource;
                await HandleVolumeWheelFallbackAndSyncAsync(isUp, src, false, count).ConfigureAwait(false);
            }
        }
        catch { }
        finally
        {
            Interlocked.Exchange(ref _wheelWorkerActive, 0);
            if (!_audioDisposed && Volatile.Read(ref _pendingWheelSteps) != 0 && Interlocked.CompareExchange(ref _wheelWorkerActive, 1, 0) == 0)
                _ = Task.Run(DrainCoalescedVolumeWheelAsync);
        }
    }

    private async Task HandleVolumeWheelFallbackAndSyncAsync(bool isUp, string source, bool isSyntheticTest, int stepMultiplier = 1)
    {
        try
        {
            var cfg = _watchers.GetKeyboardMediaConfigSnapshot();
            string rawKey = isUp ? "VolumeUp" : "VolumeDown";
            if (!cfg.Enabled && !isSyntheticTest) return;

            EnsureDefaultVolumeSubscription();
            float step = (isUp ? 1f : -1f) * (Math.Clamp(cfg.VolumeStepPct, 1, 10) / 100f) * Math.Clamp(stepMultiplier, 1, 10);
            string wheelMode = cfg.WheelTargetMode ?? "SyncedActiveOutputs";

            float volBefore = -1f;
            bool muteBefore = false;
            string defId = "";
            using (var en = new MMDeviceEnumerator())
            {
                using var def = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                defId = def.ID;
                volBefore = def.AudioEndpointVolume.MasterVolumeLevelScalar;
                muteBefore = def.AudioEndpointVolume.Mute;
            }

            if (!isSyntheticTest)
                await Task.Delay(26).ConfigureAwait(false);

            // Custom wheel target modes: SpecificDevice or VoiceCommsOnly (restore Default if Windows also nudged it!)
            if (wheelMode is "SpecificDevice" or "VoiceCommsOnly")
            {
                using var enCustom = new MMDeviceEnumerator();
                MMDevice? targetDev = null;
                if (wheelMode == "VoiceCommsOnly")
                {
                    try { targetDev = enCustom.GetDefaultAudioEndpoint(DataFlow.Render, Role.Communications); } catch { }
                }
                else if (!string.IsNullOrWhiteSpace(cfg.WheelTargetDeviceId))
                {
                    try { targetDev = enCustom.GetDevice(cfg.WheelTargetDeviceId); } catch { }
                }

                if (targetDev != null)
                {
                    using (targetDev)
                    {
                        if (!string.Equals(targetDev.ID, defId, StringComparison.OrdinalIgnoreCase))
                        {
                            // Undo Windows' default-device step if Windows moved Default while wheel is pinned to another device
                            try
                            {
                                using var defRestore = enCustom.GetDevice(defId);
                                if (Math.Abs(defRestore.AudioEndpointVolume.MasterVolumeLevelScalar - volBefore) >= 0.004f)
                                    defRestore.AudioEndpointVolume.MasterVolumeLevelScalar = volBefore;
                            }
                            catch { }
                            float tCur = targetDev.AudioEndpointVolume.MasterVolumeLevelScalar;
                            float tNext = Math.Clamp(tCur + step, 0f, 1f);
                            if (isUp && targetDev.AudioEndpointVolume.Mute) targetDev.AudioEndpointVolume.Mute = false;
                            targetDev.AudioEndpointVolume.MasterVolumeLevelScalar = tNext;
                            RecordKeyEventLog(rawKey, source, wheelMode, $"{GetCachedFriendlyName(targetDev)} ({(int)Math.Round(tNext * 100)}%)");
                            return;
                        }
                    }
                }
            }

            bool syncOthers = cfg.SyncVolumeWheelAcrossActiveOutputs
                           && (_router?.IsVolumeSyncEnabled ?? true)
                           && (wheelMode is "SyncedActiveOutputs" or "AllPhysicalOutputs");
            bool allPhys = wheelMode == "AllPhysicalOutputs";

            using (var en2 = new MMDeviceEnumerator())
            {
                using var def2 = en2.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                float volAfter = def2.AudioEndpointVolume.MasterVolumeLevelScalar;
                bool windowsMovedDefault = !isSyntheticTest && Math.Abs(volAfter - volBefore) >= 0.004f;

                if (windowsMovedDefault)
                {
                    string tgt = syncOthers
                        ? $"Synced Volume ({(int)Math.Round(volAfter * 100)}%)"
                        : $"Main Volume ({(int)Math.Round(volAfter * 100)}%)";
                    RecordKeyEventLog(rawKey, source, wheelMode, tgt);
                    return;
                }

                bool atRail = (isUp && volBefore >= 0.998f) || (!isUp && volBefore <= 0.002f);
                if (!atRail)
                {
                    float next = Math.Clamp(volBefore + step, 0f, 1f);
                    if (isUp && muteBefore) def2.AudioEndpointVolume.Mute = false;
                    def2.AudioEndpointVolume.MasterVolumeLevelScalar = next;
                    if (syncOthers)
                        SyncSecondaryPhysicalEndpoints(defId, step, isUp && muteBefore ? false : null, skipRouterMirrorsForDelta: false, allPhysical: allPhys);
                    RecordKeyEventLog(rawKey, source, wheelMode, $"Direct CoreAudio Volume ({(int)Math.Round(next * 100)}%)");
                }
                else if (syncOthers)
                {
                    SyncSecondaryPhysicalEndpoints(defId, step, isUp ? false : null, skipRouterMirrorsForDelta: false, allPhysical: allPhys);
                    RecordKeyEventLog(rawKey, source, wheelMode, $"Synced Active Outputs ({(isUp ? "100%" : "0%")} rail)");
                }
            }
        }
        catch { }
    }

    private async Task ExecuteConfigurableButtonActionAsync(string rawKey, string source, string configuredAction, bool isSyntheticTest)
    {
        var cfg = _watchers.GetKeyboardMediaConfigSnapshot();
        if (!cfg.Enabled && !isSyntheticTest) return;

        string act = string.IsNullOrWhiteSpace(configuredAction) ? "AutoMediaSmart" : configuredAction;
        if (act == "Disabled")
        {
            RecordKeyEventLog(rawKey, source, act, "Ignored (Disabled by user)");
            return;
        }

        switch (act)
        {
            case "GlobalMuteAll":
            case "MuteMainOnly":
                await HandleGlobalMuteKeyAsync(rawKey, source, act == "GlobalMuteAll", isSyntheticTest).ConfigureAwait(false);
                return;

            case "MuteVoiceOnly":
            {
                try
                {
                    using var en = new MMDeviceEnumerator();
                    using var cm = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Communications);
                    bool next = !cm.AudioEndpointVolume.Mute;
                    cm.AudioEndpointVolume.Mute = next;
                    RecordKeyEventLog(rawKey, source, act, $"Voice Output {(next ? "MUTED" : "UNMUTED")} ({GetCachedFriendlyName(cm)})");
                }
                catch { }
                return;
            }

            case "MuteMicToggle":
            {
                var res = ToggleDefaultMicMute();
                RecordKeyEventLog(rawKey, source, act, res.Ok ? $"Mic {(res.Muted ? "MUTED" : "LIVE")} ({res.Friendly})" : "No active mic");
                return;
            }

            case "DeafenAudioAndMic":
            {
                await HandleGlobalMuteKeyAsync(rawKey, source, syncAllOutputs: true, isSyntheticTest).ConfigureAwait(false);
                var mRes = ToggleDefaultMicMute();
                RecordKeyEventLog(rawKey, source, act, $"Deafen Toggle (Audio + Mic {(mRes.Muted ? "MUTED" : "LIVE")})");
                return;
            }

            case "CycleAudioPreset":
            {
                string[] modes = { "SoloHeadphone1", "SoloSpeakers", "AllTogether" };
                string pick = modes[Interlocked.Increment(ref _audioCycleIdx) % modes.Length];
                await SetAudioMatrixModeAsync(pick).ConfigureAwait(false);
                RecordKeyEventLog(rawKey, source, act, $"Cycled Audio -> {pick}");
                return;
            }

            case "SwitchDisplayDeskTv":
                _watchers.TriggerNamedShortcutAction("displaySwitch");
                RecordKeyEventLog(rawKey, source, act, "Toggled Desk <-> TV Display");
                return;

            case "ToggleOverlay":
                _watchers.TriggerNamedShortcutAction("toggleOverlay");
                RecordKeyEventLog(rawKey, source, act, "Toggled Performance Overlay");
                return;

            case "JukeboxOnly":
                DispatchToJukeboxOnly(rawKey, source, act);
                return;

            case "CinemaOnly":
                if (_cinema != null && _cinema.TryDispatchGlobalCinemaMediaKey(rawKey, out string cinTgt, forceEvenIfForeground: true))
                    RecordKeyEventLog(rawKey, source, act, cinTgt);
                else
                    RecordKeyEventLog(rawKey, source, act, "SmartCinema not open");
                return;

            case "OsDefaultOnly":
                RecordKeyEventLog(rawKey, source, act, "Windows Default SMTC");
                return;

            default: // AutoMediaSmart
                RouteTransportMediaKey(rawKey, source, isSyntheticTest);
                return;
        }
    }

    private void DispatchToJukeboxOnly(string rawKey, string source, string mappedAct)
    {
        string jsAction = rawKey switch
        {
            "MediaPrev" => "prev",
            "MediaNext" => "next",
            "MediaStop" => "stop",
            _ => "playPause"
        };
        QueueMusicCommand(jsAction);
        string tgt = string.IsNullOrWhiteSpace(_jukeboxTrackTitle) ? "UCC Music Jukebox" : $"UCC Jukebox ({_jukeboxTrackTitle})";
        RecordKeyEventLog(rawKey, source, mappedAct, tgt);
    }

    private async Task HandleGlobalMuteKeyAsync(string rawKey, string source, bool syncAllOutputs, bool isSyntheticTest)
    {
        try
        {
            var cfg = _watchers.GetKeyboardMediaConfigSnapshot();
            if (!cfg.Enabled && !isSyntheticTest) return;

            EnsureDefaultVolumeSubscription();
            bool muteBefore;
            string defId;
            using (var en = new MMDeviceEnumerator())
            {
                using var def = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                defId = def.ID;
                muteBefore = def.AudioEndpointVolume.Mute;
            }

            if (!isSyntheticTest && rawKey == "VolumeMute")
                await Task.Delay(28).ConfigureAwait(false);

            bool targetMute;
            using (var en2 = new MMDeviceEnumerator())
            {
                using var def2 = en2.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                bool muteAfter = def2.AudioEndpointVolume.Mute;
                if (!isSyntheticTest && rawKey == "VolumeMute" && muteAfter != muteBefore)
                {
                    targetMute = muteAfter;
                }
                else
                {
                    targetMute = !muteBefore;
                    def2.AudioEndpointVolume.Mute = targetMute;
                }
            }

            if (syncAllOutputs)
                SyncSecondaryPhysicalEndpoints(defId, null, targetMute, skipRouterMirrorsForDelta: true, allPhysical: true);

            string tgt = syncAllOutputs
                ? (targetMute ? "All Outputs Muted (Volume Off)" : "All Outputs Unmuted")
                : (targetMute ? "Main Output Muted" : "Main Output Unmuted");
            RecordKeyEventLog(rawKey, source, syncAllOutputs ? "GlobalMuteAll" : "MuteMainOnly", tgt);
            _runner.Log("Keyboard Media", $"{rawKey} -> {tgt}");
        }
        catch { }
    }

    private void RouteTransportMediaKey(string action, string source, bool isSyntheticTest)
    {
        var cfg = _watchers.GetKeyboardMediaConfigSnapshot();
        if (!cfg.Enabled || !cfg.RouteMediaKeysEverywhere)
        {
            if (!isSyntheticTest)
            {
                RecordKeyEventLog(action, source, "OsDefaultOnly", "OS Default (UCC Routing Off)");
                return;
            }
        }

        string jsAction = action switch
        {
            "MediaPrev" => "prev",
            "MediaNext" => "next",
            "MediaStop" => "stop",
            _ => "playPause"
        };

        bool uccFg = false;
        try { uccFg = _isUccForegroundGetter?.Invoke() == true; } catch { }
        bool cinemaOpen = IsAnyCinemaPlayerRunning();
        string? activeExternalApp = DetectActiveExternalMediaAudioSession();

        bool routeToJukebox = CinemaAndSystemService.MusicActive || _jukeboxPlaying
            || (uccFg && (_jukeboxActive || (_uccOnMusicTab && jsAction == "playPause")))
            || (_jukeboxActive && !cinemaOpen && string.IsNullOrEmpty(activeExternalApp));

        if (routeToJukebox)
        {
            QueueMusicCommand(jsAction);
            string tgt = string.IsNullOrWhiteSpace(_jukeboxTrackTitle)
                ? "UCC Music Jukebox"
                : $"UCC Jukebox ({_jukeboxTrackTitle})";
            RecordKeyEventLog(action, source, "AutoMediaSmart", tgt);
            _runner.Log("Keyboard Media", $"{action} -> {tgt}");
            return;
        }

        if (_cinema != null && _cinema.TryDispatchGlobalCinemaMediaKey(action, out string cinemaTarget, forceEvenIfForeground: isSyntheticTest))
        {
            RecordKeyEventLog(action, source, "AutoMediaSmart", cinemaTarget);
            _runner.Log("Keyboard Media", $"{action} -> {cinemaTarget}");
            return;
        }

        if (isSyntheticTest)
        {
            byte vk = action switch
            {
                "MediaNext" => 0xB0,
                "MediaPrev" => 0xB1,
                "MediaStop" => 0xB2,
                _ => 0xB3
            };
            Interlocked.Exchange(ref _suppressSyntheticVkUntilTick, Environment.TickCount64 + 220);
            keybd_event(vk, 0, 0, UIntPtr.Zero);
            keybd_event(vk, 0, 0x0002, UIntPtr.Zero);
        }

        string extTgt = !string.IsNullOrEmpty(activeExternalApp)
            ? $"Windows SMTC ({activeExternalApp})"
            : "Windows SMTC (Active Media App)";
        RecordKeyEventLog(action, source, "AutoMediaSmart", extTgt);
        _runner.Log("Keyboard Media", $"{action} -> {extTgt}");
    }

    private static bool IsAnyCinemaPlayerRunning()
    {
        var snapshot=ActiveProcessSnapshotService.Shared.GetSnapshot(1200);
        return (snapshot.PidsByStem.TryGetValue("mpv",out var mpv) && mpv.Any(pid=>!CinemaAndSystemService.IsMusicPlayer(pid))) ||
            ActiveProcessSnapshotService.AnyProcessRunning(1200,"mpc-hc64","mpc-hc","mpc-be64","vlc");
    }

    private string? DetectActiveExternalMediaAudioSession()
    {
        try
        {
            string[] mediaProcs = { "qobuz", "spotify", "firefox", "msedge", "chrome", "brave", "itunes", "foobar2000", "musicbee", "tidal" };
            using var en = new MMDeviceEnumerator();
            foreach (var dev in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                try
                {
                    var sessions = dev.AudioSessionManager.Sessions;
                    for (int i = 0; i < sessions.Count; i++)
                    {
                        var s = sessions[i];
                        try
                        {
                            int pid = (int)s.GetProcessID;
                            if (pid <= 0 || s.IsSystemSoundsSession) continue;
                            float peak = 0f;
                            try { peak = s.AudioMeterInformation.MasterPeakValue; } catch { }
                            if (peak <= 0.0015f) continue;
                            try
                            {
                                using var pr = System.Diagnostics.Process.GetProcessById(pid);
                                string pn = pr.ProcessName;
                                if (mediaProcs.Any(m => pn.Contains(m, StringComparison.OrdinalIgnoreCase)))
                                    return pn;
                            }
                            catch { }
                        }
                        finally { try { s.Dispose(); } catch { } }
                    }
                }
                catch { }
                finally { try { dev.Dispose(); } catch { } }
            }
        }
        catch { }
        return null;
    }

    private void RefreshDetectedMediaKeyboards(bool force = false)
    {
        if (!force && _cachedMediaKeyboards != null && (DateTime.UtcNow - _lastKbScanUtc).TotalSeconds < 20)
            return;
        _lastKbScanUtc = DateTime.UtcNow;

        var names = new List<string>();
        bool hasRazer = false;
        bool hasLogi = false;
        var genericRx = new Regex(@"(?i)^(usb-verbundger.*|usb composite device|usb-eingabeger.*|usb input device|hid-tastatur|hid keyboard device|standard\s*ps/2.*|hid-konformes.*|hid-compliant.*|razer control device|rzvirt.*)$");
        var mouseNameRx = new Regex(@"(?i)(mouse|maus|basilisk|deathadder|viper|naga|superlight|g502|g305|rival|aerox)");

        try
        {
            // Fast zero-WMI scan across all live Keyboard & USB composite devices using CfgMgr32 BusReportedDeviceDesc!
            foreach (var rootName in new[] { "HID", "USB" })
            {
                using var root = Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{rootName}");
                if (root == null) continue;
                foreach (var vidPid in root.GetSubKeyNames())
                {
                    if (!vidPid.Contains("VID_", StringComparison.OrdinalIgnoreCase)) continue;
                    string? vendor = NativePnpCfgMgr.LookupUsbVendor(vidPid);
                    using var sub = root.OpenSubKey(vidPid);
                    if (sub == null) continue;
                    foreach (var inst in sub.GetSubKeyNames())
                    {
                        string fullId = $@"{rootName}\{vidPid}\{inst}";
                        if (!NativePnpCfgMgr.TryLocate(fullId, out uint devInst, out bool isLive) || !isLive)
                            continue;
                        using var k = sub.OpenSubKey(inst);
                        string cls = k?.GetValue("Class")?.ToString() ?? "";
                        string regDesc = k?.GetValue("FriendlyName")?.ToString() ?? k?.GetValue("DeviceDesc")?.ToString() ?? "";
                        int semi = regDesc.LastIndexOf(';');
                        if (semi >= 0 && semi + 1 < regDesc.Length) regDesc = regDesc[(semi + 1)..];

                        string? busDesc = NativePnpCfgMgr.GetStringProp(devInst, ref NativePnpCfgMgr.KeyBusReportedDesc);
                        string candidate = !string.IsNullOrWhiteSpace(busDesc) && !genericRx.IsMatch(busDesc) ? busDesc.Trim() : regDesc.Trim();
                        if (string.IsNullOrWhiteSpace(candidate) || genericRx.IsMatch(candidate) || mouseNameRx.IsMatch(candidate))
                            continue;

                        bool isKbd = cls.Equals("Keyboard", StringComparison.OrdinalIgnoreCase)
                            || Regex.IsMatch(candidate, @"(?i)(keyboard|tastatur|blackwidow|huntsman|g815|g915|g512|g413|g213|pro\s*x\s*tkl|wooting|keychron|k65|k70|k95|k100|apex|alloy|rog\s*azoth|rog\s*strix\s*scope|ducky|glorious|gmmk|epomaker|aula|akko|qmk|via)");
                        if (!isKbd) continue;

                        if (!string.IsNullOrWhiteSpace(vendor) && !candidate.Contains(vendor.Split(' ')[0], StringComparison.OrdinalIgnoreCase))
                            candidate = $"{vendor.Split(' ')[0]} {candidate}";

                        if (vidPid.Contains("VID_1532", StringComparison.OrdinalIgnoreCase)) hasRazer = true;
                        if (vidPid.Contains("VID_046D", StringComparison.OrdinalIgnoreCase)) hasLogi = true;
                        if (!names.Any(n => n.Equals(candidate, StringComparison.OrdinalIgnoreCase) || n.Contains(candidate, StringComparison.OrdinalIgnoreCase) || candidate.Contains(n, StringComparison.OrdinalIgnoreCase)))
                            names.Add(candidate);
                    }
                }
            }
        }
        catch { }

        if (names.Count == 0) names.Add("Universal Windows HID Keyboard");
        _cachedHasRazerKeyboard = hasRazer;
        _cachedHasLogitechKeyboard = hasLogi;
        _cachedMediaKeyboards = names;
    }

    public object EnsureKeyboardDriverHealthyIfConfigured()
    {
        if (PcProfileManager.LocalOnly)
            return new {ok=false,healed=false,message="Razer launch is unavailable in a local preview."};
        try
        {
            RefreshDetectedMediaKeyboards(force: true);
            if (!_cachedHasRazerKeyboard)
                return new { ok = true, healed = false, message = "No Razer Synapse keyboard helper required." };

            // Do not change the user's Windows GPU allocation or lighting settings.
            string razerExe = UniversalPlatformResolver.ResolveToolExe("razer-engine");
            int count = ActiveProcessSnapshotService.CountRunningProcesses("RazerAppEngine", maxAgeMs: 0);
            if (count > 0)
                return new { ok = true, healed = false, razerProcesses = count, message = $"Razer AppEngine is running ({count} processes). Test the media keys to verify operation." };

            if (!File.Exists(razerExe))
                return new { ok = false, healed = false, razerProcesses = 0, message = "RazerAppEngine.exe is not running." };

            _runner.LaunchDetached(razerExe, "--url-params=apps=synapse,chroma-app --launch-force-hidden=synapse,chroma-app --autoStart=1");
            bool detected = SpinWait.SpinUntil(() => ActiveProcessSnapshotService.CountRunningProcesses("RazerAppEngine",maxAgeMs:100)>0,2200);
            _runner.Log("Keyboard Media",detected?"Razer AppEngine started":"Razer AppEngine launch not confirmed");
            return new {ok=detected,healed=detected,message=detected?
                "Razer AppEngine started. Test the media keys on your keyboard.":
                "Startup was requested but Razer AppEngine has not been detected."};
        }
        catch (Exception ex)
        {
            return new { ok = false, healed = false, message = ex.Message };
        }
    }

    public object AlignPhysicalOutputVolumes(int? targetVolumePct = null)
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            var def = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            float scalar = targetVolumePct.HasValue
                ? Math.Clamp(targetVolumePct.Value, 0, 100) / 100f
                : def.AudioEndpointVolume.MasterVolumeLevelScalar;
            int pct = (int)Math.Round(scalar * 100);

            var aligned = new List<string>();
            bool hasOwnerMmxEq = File.Exists(OwnerMicTxtPath);
            foreach (var dev in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                try
                {
                    string nm = GetCachedFriendlyName(dev);
                    if (NativeAudioRouterService.IsAnyVirtualDeviceName(nm)) continue;
                    if (nm.Contains("XG32UCWMG", StringComparison.OrdinalIgnoreCase) && !string.Equals(dev.ID, def.ID, StringComparison.OrdinalIgnoreCase))
                        continue;
                    dev.AudioEndpointVolume.MasterVolumeLevelScalar = scalar;
                    if (dev.AudioEndpointVolume.Mute) dev.AudioEndpointVolume.Mute = false;
                    aligned.Add(BuildUniqueShortLabel(nm, nm, hasOwnerMmxEq));
                }
                catch { }
                finally { try { dev.Dispose(); } catch { } }
            }
            def.Dispose();
            string msg = $"Aligned {aligned.Count} active outputs to {pct}% ({string.Join(" + ", aligned)}) — volume wheel now moves them together!";
            _runner.Log("Keyboard Media", msg);
            return new { ok = true, volumePct = pct, alignedDevices = aligned, message = msg };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Failed aligning output volumes: {ex.Message}" };
        }
    }

    public object GetKeyboardMediaStatus(
        List<(string Id, string Name, int VolPct, bool Muted)>? precomputedRenders = null,
        string? precomputedDefaultId = null,
        string? precomputedCommsId = null)
    {
        RefreshDetectedMediaKeyboards();
        var cfg = _watchers.GetKeyboardMediaConfigSnapshot();

        int razerCount = 0;
        if (_cachedHasRazerKeyboard)
        {
            razerCount = ActiveProcessSnapshotService.CountRunningProcesses("RazerAppEngine");
        }

        int defaultVolPct = 0;
        bool defaultMuted = false;
        bool allPhysicalMuted = true;
        int physicalCount = 0;
        var syncedLabels = new List<string>();
        bool hasOwnerMmxEq = File.Exists(OwnerMicTxtPath);

        if (precomputedRenders != null)
        {
            string defId = precomputedDefaultId ?? "";
            string commsId = precomputedCommsId ?? "";
            foreach (var d in precomputedRenders)
            {
                bool isDef = string.Equals(d.Id, defId, StringComparison.OrdinalIgnoreCase);
                if (isDef)
                {
                    defaultVolPct = d.VolPct;
                    defaultMuted = d.Muted;
                }
                if (NativeAudioRouterService.IsAnyVirtualDeviceName(d.Name)) continue;
                physicalCount++;
                if (!d.Muted) allPhysicalMuted = false;
                bool isComms = string.Equals(d.Id, commsId, StringComparison.OrdinalIgnoreCase);
                bool isRealtek = d.Name.Contains("Realtek", StringComparison.OrdinalIgnoreCase);
                if (isDef || (cfg.SyncVolumeWheelAcrossActiveOutputs && (isComms || isRealtek)))
                {
                    syncedLabels.Add($"{BuildUniqueShortLabel(d.Name, d.Name, hasOwnerMmxEq)} ({(d.Muted ? "Muted" : d.VolPct + "%")})");
                }
            }
        }
        else
        {
            try
            {
                using var en = new MMDeviceEnumerator();
                string defId = "";
                string commsId = "";
                try
                {
                    using var def = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                    defId = def.ID;
                    defaultVolPct = (int)Math.Round(def.AudioEndpointVolume.MasterVolumeLevelScalar * 100);
                    defaultMuted = def.AudioEndpointVolume.Mute;
                }
                catch { }
                try
                {
                    using var cm = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Communications);
                    commsId = cm.ID;
                }
                catch { }

                foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                {
                    try
                    {
                        string nm = GetCachedFriendlyName(d);
                        if (NativeAudioRouterService.IsAnyVirtualDeviceName(nm)) continue;
                        physicalCount++;
                        bool m = d.AudioEndpointVolume.Mute;
                        if (!m) allPhysicalMuted = false;
                        bool isDef = string.Equals(d.ID, defId, StringComparison.OrdinalIgnoreCase);
                        bool isComms = string.Equals(d.ID, commsId, StringComparison.OrdinalIgnoreCase);
                        bool isRealtek = nm.Contains("Realtek", StringComparison.OrdinalIgnoreCase);
                        if (isDef || (cfg.SyncVolumeWheelAcrossActiveOutputs && (isComms || isRealtek)))
                        {
                            int v = (int)Math.Round(d.AudioEndpointVolume.MasterVolumeLevelScalar * 100);
                            syncedLabels.Add($"{BuildUniqueShortLabel(nm, nm, hasOwnerMmxEq)} ({(m ? "Muted" : v + "%")})");
                        }
                    }
                    catch { }
                    finally { try { d.Dispose(); } catch { } }
                }
            }
            catch { }
        }

        if (physicalCount == 0) allPhysicalMuted = defaultMuted;

        List<object> recentLogs;
        lock (_keyLogLock) { recentLogs = _recentKeyEvents.ToList(); }

        return new
        {
            enabled = cfg.Enabled,
            universalHidStandard = true,
            rawInputActive = _watchers.IsRawMediaRegistered,
            keyboards = _cachedMediaKeyboards ?? new List<string>(),
            hasRazerKeyboard = _cachedHasRazerKeyboard,
            hasLogitechKeyboard = _cachedHasLogitechKeyboard,
            razerSynapseHealthy = !_cachedHasRazerKeyboard || razerCount > 0,
            razerProcessCount = razerCount,
            wheelMode = "Audio Volume Only (Scroll Disabled)",
            defaultVolumePct = defaultVolPct,
            defaultMuted,
            allPhysicalMuted,
            syncedOutputs = syncedLabels,
            jukeboxActive = _jukeboxActive,
            jukeboxPlaying = _jukeboxPlaying,
            jukeboxTrack = _jukeboxTrackTitle,
            config = cfg,
            recentEvents = recentLogs,
            telemetry = new
            {
                lastKey = _lastMediaKey,
                lastSource = _lastMediaSource,
                lastTarget = _lastMediaTarget,
                lastTime = _lastMediaKeyUtc == DateTime.MinValue ? "" : _lastMediaKeyUtc.ToLocalTime().ToString("HH:mm:ss"),
                ageMs = _lastMediaKeyUtc == DateTime.MinValue ? -1 : (long)Math.Max(0, (DateTime.UtcNow - _lastMediaKeyUtc).TotalMilliseconds),
                wheelEvents = Interlocked.Read(ref _wheelEvents),
                muteEvents = Interlocked.Read(ref _muteEvents),
                prevEvents = Interlocked.Read(ref _prevEvents),
                playStopEvents = Interlocked.Read(ref _playStopEvents),
                nextEvents = Interlocked.Read(ref _nextEvents)
            }
        };
    }

    // =========================================================================
    // TOOL #19 — VOICEMEETER NATIVE C-API MIXER SNAPSHOT, SCRIPTING & RESTART
    // =========================================================================
    public object GetVoicemeeterMixerSnapshot() => _voicemeeterBridge.GetMixerSnapshot();

    public object ApplyVoicemeeterScript(string script)
    {
        var (ok, rc, msg) = _voicemeeterBridge.ExecuteScript(script, allowAutoLaunch: true);
        if (ok)
        {
            string preview = ProcessRunner.SanitizeSingleLine(script, 120);
            FlightRecorder.RecordEvent("Audio", "VoicemeeterScript", preview);
            _runner.Log("Voicemeeter", $"Applied script: {preview}");
        }
        return new
        {
            ok,
            returnCode = rc,
            message = msg,
            state = _voicemeeterBridge.GetMixerSnapshot()
        };
    }

    public object RestartVoicemeeterAudioEngine()
    {
        var (ok, rc, msg) = _voicemeeterBridge.ExecuteScript("Command.Restart = 1;", allowAutoLaunch: false);
        if (ok)
        {
            FlightRecorder.RecordEvent("Audio", "VoicemeeterRestartEngine", "Command.Restart = 1;");
            _runner.Log("Voicemeeter", "Restarted Voicemeeter audio engine (instant anti-crackle resync)");
            LiveEventBus.Emit(
                category: "hardware_audio_display",
                title: "Voicemeeter Audio Engine Restarted",
                summary: "Executed Command.Restart = 1 via VoicemeeterRemote64.dll to clear sample-rate buffer crackle.",
                severity: "success",
                refreshTargets: new[] { "audio" },
                jumpTarget: new LiveEventJumpTarget { Tab = "tab-audio", Label = "Audio Mixer" },
                source: "Voicemeeter Bridge");
        }
        return new
        {
            ok,
            returnCode = rc,
            message = ok ? "Restarted Voicemeeter audio engine cleanly (Command.Restart = 1)!" : msg
        };
    }

    public object LoadVoicemeeterXmlProfile(string xmlPath)
    {
        if (string.IsNullOrWhiteSpace(xmlPath))
            return new { ok = false, message = "Voicemeeter XML profile path is required." };

        string clean = xmlPath.Trim().Trim('"');
        if (!clean.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || !File.Exists(clean))
            return new { ok = false, message = "Specified Voicemeeter .xml profile file was not found." };

        string escaped = clean.Replace("\"", "");
        var (ok, rc, msg) = _voicemeeterBridge.ExecuteScript($"Command.Load = \"{escaped}\";", allowAutoLaunch: true);
        if (ok)
        {
            string fileName = Path.GetFileName(clean);
            FlightRecorder.RecordEvent("Audio", "VoicemeeterLoadXml", fileName);
            UnifiedChangeLedger.RecordChange("Voicemeeter Profile", "Active Voicemeeter XML", "Prior Mixer State", fileName);
            _runner.Log("Voicemeeter", $"Loaded XML profile: {fileName}");
        }
        return new
        {
            ok,
            returnCode = rc,
            xmlPath = clean,
            message = ok ? $"Loaded Voicemeeter XML profile '{Path.GetFileName(clean)}'!" : msg,
            state = _voicemeeterBridge.GetMixerSnapshot()
        };
    }

    public void Dispose()
    {
        _audioDisposed = true;
        try { _voicemeeterBridge.Dispose(); } catch { }
        MMDevice? devToFree;
        lock (_volSubLock)
        {
            devToFree = _subscribedDefaultDev;
            _subscribedDefaultDev = null;
            _subscribedDefaultId = "";
        }
        if (devToFree != null)
        {
            try
            {
                var unsub = Task.Run(() =>
                {
                    try { devToFree.AudioEndpointVolume.OnVolumeNotification -= OnDefaultVolumeNotification; } catch { }
                    try { devToFree.Dispose(); } catch { }
                });
                unsub.Wait(400);
            }
            catch { }
        }
    }
}
