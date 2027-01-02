using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

namespace UltimateControlCenter.Services;

public sealed class GameOverlayConfig
{
    public bool Enabled { get; set; } = false;
    public string Mode { get; set; } = "Full"; // Full | Compact | Minimal
    public string Corner { get; set; } = "top-left"; // top-left | top-right | bottom-left | bottom-right
    public int OpacityPct { get; set; } = 88;
    public int ScalePct { get; set; } = 100;
    public bool ShowBothOverlays { get; set; }
    public bool RtssMirror { get; set; } = true;
    public bool ShowSparkline { get; set; } = true;
    public bool ShowSensors { get; set; } = true;
    public bool ShowDesktop { get; set; } = true;
    public bool ShowPacing { get; set; } = true;
    public bool ShowCpu { get; set; } = true;
    public bool ShowGpu { get; set; } = true;
    public bool ShowMemory { get; set; } = true;
    public bool ShowProcesses { get; set; } = true;
    public int MarginPx { get; set; } = 18;
    public int WarningFps { get; set; } = 60;
    public int GraphCeilingMs { get; set; } = 50;
    public int CpuWarningC { get; set; } = 90;
    public int StutterCountWarning { get; set; } = 6;
    public string AccentColor { get; set; } = "#3DAEE9";
    public string TextColor { get; set; } = "#EEF2F6";
    public string PanelColor { get; set; } = "#070A10";
    public string WarningColor { get; set; } = "#FFB341";
    public Dictionary<string,string> GameModes { get; set; } = new();
    internal GameOverlayConfig Copy()
    {
        var copy=(GameOverlayConfig)MemberwiseClone();
        copy.GameModes=new(GameModes);
        return copy;
    }
    internal string EffectiveMode(string key) => key!="" && GameModes.TryGetValue(key,out var local) ? local : Mode;
    public bool AutoRecordGames { get; set; } = true;
    public bool PresentMonFallback { get; set; } = true;
    public int HotspotWarningC { get; set; } = 98;
    public int StutterFloorMs { get; set; } = 22;
    public double StutterMultiplier { get; set; } = 2.2;
    public bool EnableAlerts { get; set; } = true;
    public bool AlertSound { get; set; } = false;
    public bool AutoLaunchHwInfo { get; set; } = UserCustomizationAndRulesService.DetectIsOwnerRigFast();
    public int PollMs { get; set; } = 500;
}

public sealed class GamePerfSession
{
    public int EvidenceVersion { get; set; }
    public double StutterFloorMs { get; set; }
    public double StutterMultiplier { get; set; }
    public double? PeakFanRpm { get; set; }
    public double? PeakFanPct { get; set; }
    public double? FanRpmAtPeakEdge { get; set; }
    public double? FanPctAtPeakEdge { get; set; }
    public string DriverTuningKey {get;set;} = "";
    public string DriverTuning {get;set;} = "";
    public string DriverFanCurve {get;set;} = "";
    public string GameplayPolicyKey {get;set;} = "";
    public int? ObservedCap {get;set;}
    public string ReviewLabel {get;set;} = "";
    public string InstallKey {get;set;} = "";
    public string OutputKey {get;set;} = "";
    public string HardwareKey {get;set;} = "";
    public string SettingsKey {get;set;} = "";
    public string SessionKey {get;set;} = "";
    public string RecordedGoal {get;set;} = "";
    public int EvidenceReadings {get;set;}
    public double P90Ms {get;set;}
    public GameStutterEvent[] StutterEvents {get;set;} = [];
    public double SampleSeconds {get;set;}
    public string GameKey {get;set;} = "";
    public string WindowSize {get;set;} = "";
    public string Scheduling {get;set;} = "";
    public double StutterThresholdMs {get;set;}
    public string CaptureBackend {get;set;} = "";
    public string OutputMode {get;set;} = "";
    public string FrameScope {get;set;} = "";
    public string SessionId { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Label { get; set; } = ""; // e.g. Baseline | After Optimization | 60s Benchmark
    public string Date { get; set; } = "";
    public string Source { get; set; } = "live"; // live | capframex | presentmon_60s
    public string Api { get; set; } = "";
    public double DurationSec { get; set; }
    public int Frames { get; set; }
    public double AvgFps { get; set; }
    public double Low1Fps { get; set; }
    public double Low01Fps { get; set; }
    public double MinFps { get; set; }
    public double MaxFps { get; set; }
    public double AvgFrameMs { get; set; }
    public double P50Ms { get; set; }
    public double P95Ms { get; set; }
    public double P99Ms { get; set; }
    public double P999Ms { get; set; }
    public double AvgGpuBusyMs { get; set; }
    public double AvgCpuWaitMs { get; set; }
    public double FpsPerWatt { get; set; }
    public int Stutters { get; set; }
    public double StuttersPerMin { get; set; }
    public double PeakCpuTemp { get; set; }
    public double PeakGpuTemp { get; set; }
    public double PeakGpuHotSpot { get; set; }
    public double PeakGpuMemTemp { get; set; }
    public double AvgCpuPpt { get; set; }
    public double AvgGpuPower { get; set; }
    public double AvgGpuUtil { get; set; }
    public double AvgCpuUtil { get; set; }
    public double MaxPptLimitPct { get; set; }
    public double MaxTdcLimitPct { get; set; }
    public double MaxEdcLimitPct { get; set; }
    public double MaxThermalLimitPct { get; set; }
    public double EarlySpikePct { get; set; }
    public bool WarmupTrimmed { get; set; }
    public string Bottleneck { get; set; } = "";
    public List<string> TopBgProcesses { get; set; } = new();
    public int WheaDelta { get; set; }

    // Active Rig & Game Configuration Fingerprint (auto-stamped on every session!)
    public string GpuProfile { get; set; } = "";
    public string PowerPlan { get; set; } = "";
    public bool HighQosAnd1MsTimer { get; set; }
    public string Resolution { get; set; } = "";
    public int RefreshHz { get; set; }
    public string DisplayMode { get; set; } = "";
    public int RtssVrrCap { get; set; }
    public string UpscalerAndMods { get; set; } = "";
    public string OptimizationEpoch { get; set; } = "";
    public string TweakSummary { get; set; } = "";
    public List<double> FrameTimelineMs { get; set; } = new();
    public List<double> GpuBusyTimelineMs { get; set; } = new();
}

public sealed class GamePerfRecord
{
    public string ExeName { get; set; } = "";
    public string GameName { get; set; } = "";
    public string Api { get; set; } = "";
    public string LastPlayed { get; set; } = "";
    public int TotalSessions { get; set; }
    public double TotalPlaySec { get; set; }
    public double AvgFps { get; set; }
    public double Low1Fps { get; set; }
    public double Low01Fps { get; set; }
    public double MinFps { get; set; }
    public double MaxFps { get; set; }
    public double AvgFrameMs { get; set; }
    public double P99Ms { get; set; }
    public double StuttersPerMin { get; set; }
    public double PeakCpuTemp { get; set; }
    public double PeakGpuTemp { get; set; }
    public double PeakGpuHotSpot { get; set; }
    public double PeakGpuMemTemp { get; set; }
    public double AvgCpuPpt { get; set; }
    public double AvgGpuPower { get; set; }
    public double AvgGpuUtil { get; set; }
    public double AvgCpuUtil { get; set; }
    public double MaxPptLimitPct { get; set; }
    public double MaxTdcLimitPct { get; set; }
    public double MaxEdcLimitPct { get; set; }
    public double MaxThermalLimitPct { get; set; }
    public double EarlySpikePct { get; set; }
    public string Bottleneck { get; set; } = "";
    public List<string> TopBgProcesses { get; set; } = new();
    public int WheaTotal { get; set; }
    public List<GamePerfSession> Sessions { get; set; } = new();
    public int? ArchivedBaselineScore { get; set; }
    public double ArchivedBaselineAvgFps { get; set; }
    public double ArchivedBaselineLow1Fps { get; set; }
    public string ArchivedAt { get; set; } = "";
    public List<GamePerfSession> ArchivedBaselineSessions { get; set; } = new();

    // Benchmark review spans score resets. Only active sessions count toward the new score.
    internal IEnumerable<GamePerfSession> BenchmarkSessions(string gameKey) =>
        ArchivedBaselineSessions.Concat(Sessions).Where(s => s.GameKey == gameKey && s.Frames > 0);
}

public sealed class OverlayLiveSnapshot
{
    public int ActiveProcessId { get; set; }
    public bool Visible { get; set; }
    public string Mode { get; set; } = "Full";
    public string Corner { get; set; } = "top-left";
    public bool RtssConnected { get; set; }
    public bool RtssMirrored { get; set; }
    public bool HwInfoConnected { get; set; }
    public string HwInfoSource { get; set; } = "";
    public bool HwInfoSm2Expired { get; set; }
    public bool IsGameActive { get; set; }
    public string BackgroundGame { get; set; } = "";
    public string ActiveApp { get; set; } = "Desktop";
    public string ActiveExe { get; set; } = "";
    public string ActiveApi { get; set; } = "";
    public string GpuProfile { get; set; } = "";
    public string GpuTuningStatus { get; set; } = "";
    public string DisplayLabel { get; set; } = "";
    internal FrameReading Reading {get;set;}
    public string FrameSource {get;set;} = "";
    public long SampledAtTick { get; set; }
    internal long NativeReadTick { get; set; }
    internal NativeGpuSnapshot? NativeReading { get; set; }
    internal NativeGpuSnapshot? PanelReading(long now) =>
        NativeReadTick>0 && now-NativeReadTick is >=0 and <=3000 && NativeReading?.NativeDriverConnected==true ? NativeReading : null;
    // Time UCC read HWiNFO, not proof the upstream sensor updated its value.
    public long HwInfoReadAtTick { get; set; }
    public long MeasurementTick {get;set;}
    public double MeasuredFps {get;set;}
    public int SessionFrames { get; set; }
    public string CaptureState { get; set; } = "";
    public double MeasuredSeconds {get;set;}
    public double SessionSec { get; set; }
    public double LiveFps { get; set; }
    public double AvgFps { get; set; }
    public double Low1Fps { get; set; }
    public double Low01Fps { get; set; }
    public double MinFps { get; set; }
    public double MaxFps { get; set; }
    public double FrameMs { get; set; }
    public double AvgFrameMs { get; set; }
    public double P99Ms { get; set; }
    public int Stutters { get; set; }
    public double StuttersPerMin { get; set; }
    public double[] SparklineMs { get; set; } = Array.Empty<double>();
    // Key live sensors from HWiNFO64 SM2
    public double? CpuTemp { get; set; }
    public double? CpuVrmTemp { get; set; }
    public double? CpuPpt { get; set; }
    public double? CpuPptCap { get; set; }
    public double? CpuTdc { get; set; }
    public double? CpuEdc { get; set; }
    public double? CpuVcore { get; set; }
    public double? CpuFan1 { get; set; }
    public double? CpuPump { get; set; }
    public double? Rail12V { get; set; }
    public double? GpuTemp { get; set; }
    public double? GpuHotSpot { get; set; }
    public double? GpuMemTemp { get; set; }
    public double? GpuPower { get; set; }
    public string GpuPowerSource { get; set; } = "";
    internal string PowerLabel => GpuPowerSource switch { "AMD ASIC" => "Chip", "HWiNFO TGP" => "TGP", _ => "Power" };
    internal string GpuSensorText()
    {
        var fields=new List<string>();
        if (GpuUtil.HasValue) fields.Add($"Load {GpuUtil:0}%");
        if (GpuTemp.HasValue) fields.Add($"{(AdlConnected?"Edge":"Temp")} {GpuTemp:0}C");
        if (GpuHotSpot.HasValue) fields.Add($"Hotspot {GpuHotSpot:0}C");
        if (GpuMemTemp.HasValue) fields.Add($"Mem {GpuMemTemp:0}C");
        if (GpuPower.HasValue) fields.Add($"{PowerLabel} {GpuPower:0}W");
        return fields.Count>0?"GPU "+string.Join("  ",fields):"GPU unavailable";
    }
    public string HudGameKey { get; set; } = "";
    public string HudGameName { get; set; } = "";
    internal bool ShowNative(GameOverlayConfig cfg) => Visible && (IsGameActive? cfg.EffectiveMode(HudGameKey)!="Off":cfg.ShowDesktop)
        && (!RtssMirrored || !cfg.RtssMirror || cfg.ShowBothOverlays);
    public double? GpuClock { get; set; }
    public double? GpuUtil { get; set; }
    public double? CpuUtil { get; set; }
    public double? PptLimitPct { get; set; }
    public double? TdcLimitPct { get; set; }
    public double? EdcLimitPct { get; set; }
    public double? ThermalLimitPct { get; set; }
    public double? RamTemp { get; set; }
    public int? WheaErrors { get; set; }
    // Always-available Windows + AMD ADL2 / NVIDIA NVML native telemetry (works on Desktop & when HWiNFO64 SM2 is off!)
    public bool AdlConnected { get; set; }
    public bool NvmlConnected { get; set; }
    public string GpuVendor { get; set; } = "";
    public string PrimaryGpuName { get; set; } = "";
    public string TelemetryBackend { get; set; } = "Windows DXGI+PDH";
    public double? GpuMemClockMhz { get; set; }
    public double? GpuVoltageMv { get; set; }
    public double? GpuFanRpm { get; set; }
    public double? GpuFanPct { get; set; }
    public int? PcieGen { get; set; }
    public int? PcieLanes { get; set; }
    public double VramUsedGb { get; set; }
    public double VramTotalGb { get; set; }
    public double? VramSharedMb { get; set; }
    public bool HasHybridIgpu { get; set; }
    public string IgpuName { get; set; } = "";
    public double IgpuUsedMb { get; set; }
    public int IgpuOffloadedCount { get; set; }
    public List<string> TopVramStealers { get; set; } = new();
    public List<string> TopRamStealers { get; set; } = new();
    public double SysCpuPct { get; set; }
    public double SysRamUsedGb { get; set; }
    public double SysRamTotalGb { get; set; }
    public double SysRamPct { get; set; }
    public string ActiveAlert { get; set; } = "";
    public string ActiveAlertLevel { get; set; } = ""; // "" | warn | critical
    public string SampledAt { get; set; } = "";
}

/// <summary>
/// Ultra-lightweight native everywhere overlay + RTSS Shared Memory v2 reader/mirror + HWiNFO64 sensor strip
/// + persistent per-game FPS / 1% Low / 0.1% Low / stutter analyzer and CapFrameX importer.
/// Zero overhead when hidden and idle; never steals focus or clicks (WS_EX_TRANSPARENT | WS_EX_NOACTIVATE).
/// </summary>
public sealed partial class GameMetricsOverlayService : IDisposable
{
    private const uint RTSS_SIG = 0x52545353; // "RTSS"
    public event Action<string, double, double>? ThermalSampleObserved;
    private const uint FILE_MAP_READ = 0x0004;
    private const uint FILE_MAP_ALL_ACCESS = 0xF001F;
    private const string OSD_OWNER = "UCC_Overlay";

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    private static readonly HashSet<string> NonGameExes = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "dwm", "csrss", "winlogon", "searchhost", "startmenuexperiencehost",
        "shellexperiencehost", "textinputhost", "applicationframehost", "systemsettings",
        "taskmgr", "ultimatecontrolcenter", "msedgewebview2", "msedge", "chrome", "firefox",
        "brave", "opera", "vivaldi", "zen", "discord", "steam", "steamwebhelper",
        "mpv", "mpvnet", "mpc-hc64", "mpc-hc", "mpc-be64", "vlc", "potplayermini64",
        "qobuz", "spotify", "qbittorrent", "rtss", "hwinfo64", "occt", "capframex",
        "radeonsoftware", "antigravity", "code", "windowsterminal", "powershell", "pwsh", "cmd",
        "razerappengine", "cloudflare warp", "obs64", "kodi", "jellyfinmediaplayer",
        "playnite.desktopapp", "playnite.fullscreenapp", "playnite.browserprocess",
        "epicgameslauncher", "epicwebhelper", "galaxyclient", "galaxyclienthelper",
        "upc", "eadesktop", "ealauncher", "battle.net", "heroic", "hydraneo", "hydra",
        "vortex", "modorganizer", "content manager", "losslessscaling", "shaderbeam",
        "nucleuscoop", "ds4windows", "lgtv companion", "sharex", "wallpaper32", "wallpaper64",
        "lively", "claude", "whatsapp.root", "llama-server"
    };

    private readonly ProcessRunner _runner;
    private readonly PerformanceDriversService _perf;
    private readonly HardwareAndTvService _hwTv;
    private readonly string _cfgPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "game-overlay-config.json");
    private readonly string _statsPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "game-perf-stats.json");

    private readonly Lock _lock = new();
    private GameOverlayConfig _cfg = new();
    private Dictionary<string, GamePerfRecord> _stats = new(StringComparer.OrdinalIgnoreCase);
    private OverlayLiveSnapshot _latest = new();

    private CancellationTokenSource? _cts;
    private Task? _pollTask;
    private Thread? _uiThread;
    private GameOverlayForm? _overlayForm;
    private volatile bool _headless;
    private volatile bool _rtssOwnsSlot;

    // Active game frame session ring
    private int _sessPid;
    private string _sessExe = "";
    private string _sessApi = "";
    private DateTime _sessStartUtc = DateTime.MinValue;
    private uint _lastRtssBufPos;
    internal readonly FrameTrial Trial=new();
    private readonly SessionFrames _sessionFrames=new();
    private readonly Queue<double> _frameTimesMs=new(18000);
    private string _captureBackend="", _outputMode="", _gameKey="", _windowSize="", _scheduling="";
    private long _nextEvidenceTick;
    internal static string MergeReading(string previous,string current)=>previous=="" || previous==current?current:"Mixed";
    private void ReadOutputEvidence(int pid)
    {
        if(Environment.TickCount64<_nextEvidenceTick)return;
        _nextEvidenceTick=Environment.TickCount64+4000;
        try
        {
            if(AvCapture.Current([pid]) is not { } target)return;
            using var proc=Process.GetProcessById(pid);
            if(proc.StartTime.ToUniversalTime()!=target.ProcessStart)return;
            _windowSize=MergeReading(_windowSize,$"{target.Width} × {target.Height}");
            var display=target.Screen;
            if(display.Width>0 && display.Height>0)_outputMode=MergeReading(_outputMode,$"{display.Width} × {display.Height} @ {display.Hz} Hz");
        _scheduling=proc.PriorityClass.ToString();
        if(proc.MainModule?.FileName is string file)
        {
            _gameKey=MergeReading(_gameKey,CinemaAndSystemService.AvKey("game",file));
            ObserveLearning(file,target);
        }
        }
        catch(Exception ex) when(ex is InvalidOperationException or System.ComponentModel.Win32Exception or ArgumentException or NotSupportedException) {}
    }
    internal static bool BenchmarkRecorderAvailable(string file,bool rtss,bool fallback,
        Func<string,bool?> readHook,Func<bool> presentMonReady,Func<string,string,bool> recognizes) =>
        rtss && readHook(Path.GetFileName(file))!=false ||
        fallback && recognizes(file,Path.GetFileName(file)) && presentMonReady();

    internal bool CanRecordBenchmark(string file)
    {
        bool rtss,fallback;
        lock (_lock)
        {
            if (!_cfg.AutoRecordGames) return false;
            rtss = _latest.RtssConnected;
            fallback = _cfg.PresentMonFallback;
        }
        return BenchmarkRecorderAvailable(file,rtss,fallback,ReadRtssProfileHookEnabled,
            () => !_headless && DateTime.UtcNow>=_presentMonBackoffUntilUtc &&
                File.Exists(ResolvePresentMonExe(recheckMissing:true)),IsExecutableInsideInstalledGameVault);
    }

    internal bool BenchmarkRecording { get { lock(_lock)return _cfg.AutoRecordGames; } }

    internal GameRunReport? LastRun(string file)
    {
        var key=CinemaAndSystemService.AvKey("game",file);
        lock(_lock)
        {
            if(!_stats.TryGetValue(Path.GetFileName(file),out var record))return null;
            var runs=record.BenchmarkSessions(key).ToArray();
            if(runs.Length==0)return null;
            return GameRunReport.Describe(runs[^1],runs.Length>1?runs[^2]:null,_cfg.HotspotWarningC);
        }
    }
    private double _floorMs=22, _multiple=2.2;
    private double _busySum;
    private long _busyCount;
    private int _rtssPid;
    private long _rtssLastSample;
    private readonly Queue<double> _sparklineMs = new(128);
    private double _peakCpuT, _peakGpuT, _peakGpuHs, _peakGpuMem;
    private double? _peakFanRpm, _peakFanPct, _fanRpmAtPeakEdge, _fanPctAtPeakEdge;
    private double _sumCpuPpt, _sumGpuPwr, _sumGpuUtil, _sumCpuUtil;
    private double _maxPptPct, _maxTdcPct, _maxEdcPct, _maxThermPct;
    private int _pptSamples, _gpuPwrSamples, _utilSamples, _cpuUtilSamples, _sessWheaStart;
    private int _earlyStutters, _totalLiveStutters;
    private List<string> _sessBgCulprits = new();
    private DateTime _lastBgSnapUtc = DateTime.MinValue;
    private long _lastHwReadTick;
    private (double? cpuT, double? vrmT, double? ppt, double? pptCap, double? tdc, double? edc, double? vcore, double? fan1, double? pump, double? r12, double? gpuT, double? gpuHs, double? gpuMem, double? gpuPwr, double? gpuClk, double? gpuUtil, double? cpuUtil, double? pptPct, double? tdcPct, double? edcPct, double? thermPct, double? ramT, int? whea, bool ok) _hwCache;
    private string _hwSourceCache = "";
    private bool _hwSm2ExpiredCache;
    private FileSystemWatcher? _cfxWatcher;
    private System.Threading.Timer? _cfxDebounceTimer;
    public event Action<string, GamePerfSession>? OnSessionSaved;
    private string _activeAlert = "";
    private string _activeAlertLevel = "";
    private DateTime _alertUntilUtc = DateTime.MinValue;
    private DateTime _lastHwLaunchUtc = DateTime.MinValue;
    private readonly NativeGpuTelemetryReader _nativeGpu = new();
    private ulong _prevIdleTicks, _prevKernelTicks, _prevUserTicks;
    private readonly Dictionary<string, DateTime> _alertCooldowns = new();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out long lpIdleTime, out long lpKernelTime, out long lpUserTime);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    private (double cpuPct, double ramUsedGb, double ramTotalGb, double ramPct) ReadWindowsSysMetrics()
    {
        double cpu = 0;
        try
        {
            if (GetSystemTimes(out long idle, out long kern, out long user))
            {
                ulong ui = (ulong)idle, uk = (ulong)kern, uu = (ulong)user;
                if (_prevKernelTicks > 0)
                {
                    ulong dIdle = ui >= _prevIdleTicks ? ui - _prevIdleTicks : 0;
                    ulong dKern = uk >= _prevKernelTicks ? uk - _prevKernelTicks : 0;
                    ulong dUser = uu >= _prevUserTicks ? uu - _prevUserTicks : 0;
                    ulong total = dKern + dUser;
                    if (total > 0) cpu = Math.Clamp(100.0 * (total - dIdle) / total, 0, 100);
                }
                _prevIdleTicks = ui; _prevKernelTicks = uk; _prevUserTicks = uu;
            }
        }
        catch { }

        double ramUsed = 0, ramTot = 0, ramPct = 0;
        try
        {
            var ms = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref ms) && ms.ullTotalPhys > 0)
            {
                ramTot = Math.Round(ms.ullTotalPhys / 1073741824.0, 1);
                ramUsed = Math.Round((ms.ullTotalPhys - ms.ullAvailPhys) / 1073741824.0, 1);
                ramPct = ms.dwMemoryLoad;
            }
        }
        catch { }
        return (Math.Round(cpu, 1), ramUsed, ramTot, ramPct);
    }

    public bool GetAutoLaunchHwInfo()
    {
        lock (_lock) return _cfg.AutoLaunchHwInfo;
    }

    public void SetAutoLaunchHwInfo(bool enabled)
    {
        lock (_lock)
        {
            _cfg.AutoLaunchHwInfo = enabled;
            SaveConfig();
        }
    }

    private void TryAutoLaunchHwInfoIfNeeded()
    {
        if (_headless) return;
        bool auto;
        lock (_lock) auto = _cfg.AutoLaunchHwInfo;
        if (!auto) return;
        if ((DateTime.UtcNow - _lastHwLaunchUtc).TotalSeconds < 60) return;
        try
        {
            if (ActiveProcessSnapshotService.IsProcessRunning("HWiNFO64")) return;
            _lastHwLaunchUtc = DateTime.UtcNow;
            if (_perf.TryLaunchHwInfoSilentNonBlocking())
                _runner.Log("Overlay", "Auto-launched HWiNFO64 silently via Scheduled Task for live SM2 sensors.");
        }
        catch { }
    }
    private DateTime _lastDisplayCheckUtc = DateTime.MinValue;
    private string _cachedDisplay = "";
    private string _cachedGpuProfile = "";
    private string _cachedGpuTuningStatus = "";

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenFileMappingW(uint dwDesiredAccess, bool bInheritHandle, string lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr MapViewOfFile(IntPtr hMap, uint dwDesiredAccess, uint offHi, uint offLo, UIntPtr bytes);

    [DllImport("kernel32.dll")]
    private static extern bool UnmapViewOfFile(IntPtr addr);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr h);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref int lpdwSize);

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    private static readonly string[] NonGameInstallerOrHelperTokens =
    {
        "installer", "displaywidgetcenter", "unins000", "uninst", "crashreport", "crashhandler", "unitycrashhandler",
        "ue4prereq", "ueprereq", "dxsetup", "vc_redist", "vcredist", "dotnet",
        "presentmon", "steamerrorreporter", "easyanticheat_eos_setup", "beservice"
    };

    // Cached foreground PID classification (<1 us on repeated ticks for same foreground PID)
    private int _lastFgCheckedPid;
    private bool _lastFgWasVaultGame;
    private string _lastFgExeName = "";
    private DateTime _lastFgCheckedUtc = DateTime.MinValue;

    // Optional PresentMon live FPS fallback when RTSS is not installed / not running
    private readonly Lock _pmLock = new();
    private Process? _presentMonProc;
    private int _presentMonTargetPid;
    private DateTime _presentMonStartedUtc = DateTime.MinValue;
    private DateTime _presentMonBackoffUntilUtc = DateTime.MinValue;
    private bool _presentMonLoggedDegraded;
    private string? _cachedPresentMonExe;
    private DateTime _lastPresentMonResolveUtc = DateTime.MinValue;
    private readonly Queue<double> _pmPendingFramesMs = new(256);
    private readonly Queue<double> _pmRollingWindowMs = new(240);
    private readonly Queue<double> _pmRollingGpuBusyMs = new(240);
    private readonly List<double> _sessionGpuBusyMs = new();
    private string _pmDetectedApi = "";
    private int _pmFramesObserved;

    public GameMetricsOverlayService(ProcessRunner runner, PerformanceDriversService perf, HardwareAndTvService hwTv)
    {
        _runner = runner;
        _perf = perf;
        _hwTv = hwTv;
        Directory.CreateDirectory(Path.GetDirectoryName(_cfgPath)!);
        LoadConfig();
        LoadStats();
    }

    private void LoadConfig()
    {
        try
        {
            string? raw = AtomicJsonStore.ReadTextOrRecoverPrev(_cfgPath);
            if (!string.IsNullOrWhiteSpace(raw))
            {
                var c = JsonSerializer.Deserialize<GameOverlayConfig>(raw, JsonOpts);
                if (c != null) _cfg = NormalizeConfig(c);
            }
        }
        catch { _cfg = new(); }
    }

    private bool _overlaySettingsSaved=true;
    private void SaveConfig()
    {
        try { AtomicJsonStore.WriteJson(_cfgPath, _cfg, JsonOpts); _overlaySettingsSaved=true; }
        catch { _overlaySettingsSaved=false; }
    }

    internal static GameOverlayConfig NormalizeConfig(GameOverlayConfig c)
    {
        static string ColorHex(string? value,string fallback)=>value is { Length:7 } && value[0]=='#' && value.Skip(1).All(char.IsAsciiHexDigit)
            ? value.ToUpperInvariant():fallback;
        c.GameModes=(c.GameModes ?? new()).Where(item=>item.Key.Length==29 && item.Key.StartsWith("game-",StringComparison.Ordinal)
            && item.Key.Skip(5).All(char.IsAsciiHexDigit) && item.Value is "Full" or "Compact" or "Minimal" or "Off")
            .ToDictionary(item=>item.Key,item=>item.Value);
        c.AccentColor=ColorHex(c.AccentColor,"#3DAEE9");
        c.TextColor=ColorHex(c.TextColor,"#EEF2F6");
        c.PanelColor=ColorHex(c.PanelColor,"#070A10");
        c.WarningColor=ColorHex(c.WarningColor,"#FFB341");
        c.MarginPx=Math.Clamp(c.MarginPx,0,160);
        c.WarningFps=Math.Clamp(c.WarningFps,1,1000);
        c.GraphCeilingMs=Math.Clamp(c.GraphCeilingMs,5,250);
        c.CpuWarningC=Math.Clamp(c.CpuWarningC,60,95);
        c.StutterCountWarning=Math.Clamp(c.StutterCountWarning,1,60);
        c.Mode = c.Mode is "Compact" or "Minimal" ? c.Mode : "Full";
        c.Corner = c.Corner is "top-right" or "bottom-left" or "bottom-right" ? c.Corner : "top-left";
        c.OpacityPct = Math.Clamp(c.OpacityPct, 40, 98);
        c.ScalePct = Math.Clamp(c.ScalePct, 80, 150);
        c.PollMs = Math.Clamp(c.PollMs, 250, 2000);
        c.HotspotWarningC=Math.Clamp(c.HotspotWarningC,70,98);
        c.StutterFloorMs=Math.Clamp(c.StutterFloorMs,8,250);
        c.StutterMultiplier=double.IsFinite(c.StutterMultiplier)?Math.Clamp(c.StutterMultiplier,1.1,10):2.2;
        return c;
    }

    private void LoadStats()
    {
        try
        {
            string? raw = AtomicJsonStore.ReadTextOrRecoverPrev(_statsPath);
            if (!string.IsNullOrWhiteSpace(raw))
            {
                var list = JsonSerializer.Deserialize<List<GamePerfRecord>>(raw, JsonOpts);
                if (list != null)
                {
                    _stats = new Dictionary<string, GamePerfRecord>(StringComparer.OrdinalIgnoreCase);
                    bool prunedNonGame = false;
                    foreach (var r in list)
                    {
                        if (string.IsNullOrWhiteSpace(r.ExeName)) continue;
                        string stem = Path.GetFileNameWithoutExtension(r.ExeName);
                        if (NonGameExes.Contains(stem) || NonGameExes.Contains(r.ExeName))
                        {
                            prunedNonGame = true;
                            continue;
                        }
                        _stats[r.ExeName] = r;
                    }
                    if (prunedNonGame) SaveStats();
                }
            }
        }
        catch { _stats = new(StringComparer.OrdinalIgnoreCase); }
    }

    private void SaveStats()
    {
        try
        {
            lock (_lock) WriteStatsLocked();
        }
        catch { }
    }

    public void Start(bool headlessOrIsolated)
    {
        _headless = headlessOrIsolated;
        if (_cts != null) return;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _pollTask = Task.Run(() => PollLoopAsync(ct), ct);

        if (!_headless)
        {
            _uiThread = new Thread(() => RunOverlayUiThread(ct))
            {
                IsBackground = true,
                Name = "UCC-GameOverlayUI"
            };
            _uiThread.SetApartmentState(ApartmentState.STA);
            _uiThread.Start();

            StartCapFrameXCapturesWatcherIfPresent();
        }
    }

    private void StartCapFrameXCapturesWatcherIfPresent()
    {
        if (_headless || PcProfileManager.PortableIsolatedMode || _cfxWatcher != null)
            return;

        try
        {
            string capDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), @"CapFrameX\Captures");
            if (!Directory.Exists(capDir)) return;

            var watcher = new FileSystemWatcher(capDir, "*.json")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                IncludeSubdirectories = false,
                EnableRaisingEvents = true
            };

            void ScheduleDebouncedImport()
            {
                try
                {
                    lock (_lock)
                    {
                        _cfxDebounceTimer ??= new System.Threading.Timer(_ =>
                        {
                            try { _ = ImportCapFrameXCapturesCore(emitToastOnNewCapture: true); }
                            catch { }
                        }, null, Timeout.Infinite, Timeout.Infinite);
                        _cfxDebounceTimer.Change(1200, Timeout.Infinite);
                    }
                }
                catch { }
            }

            watcher.Created += (_, _) => ScheduleDebouncedImport();
            watcher.Changed += (_, _) => ScheduleDebouncedImport();
            watcher.Renamed += (_, _) => ScheduleDebouncedImport();
            _cfxWatcher = watcher;
        }
        catch { }
    }

    private void RunOverlayUiThread(CancellationToken ct)
    {
        try
        {
            using var form = new GameOverlayForm();
            _overlayForm = form;
            form.CreateControl();
            _ = form.Handle; // force HWND
            using var tmr = new System.Windows.Forms.Timer { Interval = 250 };
            tmr.Tick += (_, _) =>
            {
                if (ct.IsCancellationRequested) { form.Close(); return; }
                OverlayLiveSnapshot snap;
                GameOverlayConfig cfg;
                lock (_lock) { snap = _latest; cfg = CloneCfg(_cfg); }
                form.ApplySnapshot(snap, cfg);
            };
            tmr.Start();
            form.FormClosed += (_, _) => Application.ExitThread();
            Application.Run();
        }
        catch (Exception ex) { _runner.Log("Overlay", "Overlay UI thread error", ex.Message, true); }
        finally { _overlayForm = null; }
    }

    private static GameOverlayConfig CloneCfg(GameOverlayConfig c) => c.Copy();

    public object ToggleOverlay(bool? forceVisible = null, string? mode = null)
    {
        bool nowVisible;
        string nowMode;
        lock (_lock)
        {
            _cfg.Enabled = forceVisible ?? !_cfg.Enabled;
            if (!string.IsNullOrWhiteSpace(mode))
                _cfg.Mode = mode is "Compact" or "Minimal" ? mode : "Full";
            nowVisible = _cfg.Enabled;
            nowMode = _cfg.Mode;
            _latest.Visible = nowVisible;
            _latest.Mode = nowMode;
            SaveConfig();
        }
        if (nowVisible) TryAutoLaunchHwInfoIfNeeded();
        else ClearRtssOsdSlot();
        _runner.Log("Overlay", $"Performance Overlay {(nowVisible ? $"ON ({nowMode})" : "OFF")} [Ctrl+Alt+O]");
        return GetStatus();
    }

    public object CycleMode()
    {
        string next;
        lock (_lock)
        {
            next = _cfg.Mode switch { "Full" => "Compact", "Compact" => "Minimal", _ => "Full" };
            _cfg.Mode = next;
            _cfg.Enabled = true;
            _latest.Mode = next;
            _latest.Visible = true;
            SaveConfig();
        }
        _runner.Log("Overlay", $"Overlay mode -> {next} [Ctrl+Alt+Shift+O]");
        return GetStatus();
    }

    public object UpdateConfig(GameOverlayConfig incoming)
    {
        lock (_lock)
        {
            _cfg = NormalizeConfig(incoming);
            _latest.Visible = _cfg.Enabled;
            _latest.Mode = _cfg.Mode;
            _latest.Corner = _cfg.Corner;
            SaveConfig();
        }
        if (!_cfg.Enabled || !_cfg.RtssMirror) ClearRtssOsdSlot();
        _runner.Log("Overlay", $"Updated overlay config: Enabled={_cfg.Enabled}, Mode={_cfg.Mode}, Corner={_cfg.Corner}, RTSS={_cfg.RtssMirror}, Opacity={_cfg.OpacityPct}%");
        return GetStatus();
    }

    public object GetStatus()
    {
        lock (_lock)
        {
            return new
            {
                ok = true,
                config = CloneCfg(_cfg),
                settingsSaved = _overlaySettingsSaved,
                effectiveMode = _latest.IsGameActive?_cfg.EffectiveMode(_latest.HudGameKey):_cfg.Mode,
                live = _latest,
                trackedGames = _stats.Values.Count(g=>IsGameExe(g.ExeName))
            };
        }
    }

    // A visible monitor renews this lease. No hardware poller is started at boot.
    private long _panelDemandUntil;
    internal OverlayLiveSnapshot SampleLivePanel()
    {
        Interlocked.Exchange(ref _panelDemandUntil,Environment.TickCount64+5500);
        return GetLiveSnapshot();
    }

    public OverlayLiveSnapshot GetLiveSnapshot()
    {
        lock (_lock) return _latest;
    }

    internal static bool IsProblematicTier(string tier) => tier is "Problematic" or "Check hardware";

    public object GetGameStats()
    {
        int problematic = 0, minor = 0, smooth = 0, awaitingPostFix = 0, totalSessions = 0;
        List<(int score, string lastPlayed, object dto)> rows;
        lock (_lock)
        {
            rows = _stats.Values.Where(g=>IsGameExe(g.ExeName)).Select(g =>
            {
                var fixState = InspectLiveGameFixState(g.ExeName, g.LastPlayed);
                bool awaitingRun = g.TotalSessions == 0 && g.ArchivedBaselineScore.HasValue;
                var diag = awaitingRun
                    ? (Score: 100, Tier: "Ready (Post-Fix)", Issues: new List<string>(), Recommendations: new List<string>
                    {
                        $"Pre-fix baseline ({g.ArchivedBaselineScore}/100 • {F1(g.ArchivedBaselineAvgFps)} AVG / {F1(g.ArchivedBaselineLow1Fps)} 1% Low) archived — play 1 match to record your new post-fix score!"
                    })
                    : DiagnoseGame(g, fixState);

                if (awaitingRun) { awaitingPostFix++; }
                else if (IsProblematicTier(diag.Tier)) problematic++;
                else if (diag.Tier == "Minor Dips") minor++;
                else if (diag.Tier == "Smooth") smooth++;
                totalSessions += g.TotalSessions;

                int? scoreDelta = (!awaitingRun && g.ArchivedBaselineScore.HasValue)
                    ? (diag.Score - g.ArchivedBaselineScore.Value)
                    : null;

                object dto = new
                {
                    g.ExeName, g.GameName, g.Api, g.LastPlayed, g.TotalSessions,
                    totalPlayMin = Math.Round(g.TotalPlaySec / 60.0, 1),
                    g.AvgFps, g.Low1Fps, g.Low01Fps, g.MinFps, g.MaxFps,
                    g.AvgFrameMs, g.P99Ms, g.StuttersPerMin,
                    g.PeakCpuTemp, g.PeakGpuTemp, g.PeakGpuHotSpot, g.PeakGpuMemTemp,
                    g.AvgCpuPpt, g.AvgGpuPower,
                    g.AvgGpuUtil, g.AvgCpuUtil, g.MaxPptLimitPct, g.MaxTdcLimitPct, g.MaxEdcLimitPct, g.MaxThermalLimitPct,
                    g.EarlySpikePct, g.Bottleneck, g.TopBgProcesses, g.WheaTotal,
                    consistencyScore = diag.Score,
                    sampleSeconds=g.Sessions.LastOrDefault()?.SampleSeconds,
                    scoreBasis="1% low divided by average FPS, with stutter, WHEA and temperature penalties",
                    tier = diag.Tier,
                    issues = diag.Issues,
                    recommendations = diag.Recommendations,
                    hasRtssVrrCap = fixState.HasRtssVrrCap,
                    rtssCapSummary = fixState.CapSummary,
                    fixAppliedAfterLastRun = !awaitingRun && fixState.FixAppliedAfterLastRun,
                    latestFixAt = fixState.LatestFixAt,
                    awaitingPostFixRun = awaitingRun,
                    archivedBaselineScore = g.ArchivedBaselineScore,
                    archivedBaselineAvgFps = g.ArchivedBaselineAvgFps,
                    archivedBaselineLow1Fps = g.ArchivedBaselineLow1Fps,
                    archivedAt = g.ArchivedAt,
                    scoreDeltaVsBaseline = scoreDelta,
                    recentSessions = g.Sessions.TakeLast(5).Reverse().ToList()
                };
                return (diag.Score, g.LastPlayed ?? "", dto);
            })
            .OrderBy(x => x.Score)
            .ThenByDescending(x => x.Item2)
            .ToList();
        }
        var games = rows.Select(r => r.dto).ToList();
        return new
        {
            ok = true,
            summary = new { totalGames = games.Count, totalSessions, smooth, minor, problematic, awaitingPostFix },
            games
        };
    }

    public object ArchivePreFixBaseline(string? exeName)
    {
        string clean = (exeName ?? "").Trim();
        if (string.IsNullOrEmpty(clean))
            return new { ok = false, message = "Game executable name is required." };

        int prevScore;
        double prevAvg, prevLow1;
        string gameName;
        lock (_lock)
        {
            if (!_stats.TryGetValue(clean, out var rec))
                return new { ok = false, message = $"No saved telemetry record found for '{clean}'." };
            if (rec.TotalSessions == 0 && rec.ArchivedBaselineScore.HasValue)
                return new { ok = true, alreadyArchived = true, message = $"{rec.GameName} baseline is already archived — launch the game to record your post-fix score!" };

            prevScore = DiagnoseGame(rec).Score;
            prevAvg = rec.AvgFps;
            prevLow1 = rec.Low1Fps;
            gameName = rec.GameName;

            if (!TryArchiveBaseline(_stats, clean, prevScore, WriteStatsLocked, _cfg.HotspotWarningC))
                return new { ok = false, message = "Could not save the baseline. The original score and recordings are unchanged. Check storage and retry." };
        }
        _runner.Log("Overlay", $"Archived pre-fix baseline for {gameName} ({prevScore}/100 • {prevAvg} AVG / {prevLow1} 1% Low).");
        return new
        {
            ok = true,
            exeName = clean,
            archivedBaselineScore = prevScore,
            message = $"Archived {gameName}'s pre-fix baseline ({prevScore}/100 • {F1(prevAvg)} AVG / {F1(prevLow1)} 1% Low). Your next session will score cleanly and show the Before → After gain!"
        };
    }

    // Called with _lock held. Never discard an A/B recording to make room for a recent run.
    internal static bool TryArchiveBaseline(Dictionary<string, GamePerfRecord> records, string key, int score, Action persist, int warning = 98)
    {
        var current = records[key];
        int recent = current.Sessions.Count - 10;
        var retained = current.ArchivedBaselineSessions.Where(s => KeepEvidence(s, warning))
            .Concat(current.Sessions.Where((s, i) => i >= recent || KeepEvidence(s, warning))).ToList();
        records[key] = new GamePerfRecord
        {
            ExeName = current.ExeName, GameName = current.GameName, Api = current.Api, LastPlayed = current.LastPlayed,
            ArchivedBaselineScore = score, ArchivedBaselineAvgFps = current.AvgFps, ArchivedBaselineLow1Fps = current.Low1Fps,
            ArchivedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
            ArchivedBaselineSessions = retained, Bottleneck = "Post-Fix Ready"
        };
        bool saved = false;
        try
        {
            persist();
            saved = true;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException)
        {
            return false;
        }
        finally
        {
            if (!saved) records[key] = current;
        }
    }

    // Ignoring a run for comparison must not erase a warning that rules out its tuning.
    private static bool KeepEvidence(GamePerfSession run, int warning) =>
        run.ReviewLabel is "A" or "B" || GameLearning.Safety(run, warning).Length != 0;

    public object ClearGameStats(string? exeName = null)
    {
        int removed;
        lock (_lock)
        {
            if (!string.IsNullOrWhiteSpace(exeName))
                removed = _stats.Remove(exeName.Trim()) ? 1 : 0;
            else
            {
                removed = _stats.Count;
                _stats.Clear();
            }
        }
        SaveStats();
        return new { ok = true, removed, message = removed > 0 ? $"Cleared {removed} game stat record(s)." : "Nothing to clear." };
    }

    public GamePerfRecord? GetRecordSnapshot(string exeName)
    {
        if (string.IsNullOrWhiteSpace(exeName)) return null;
        lock (_lock)
        {
            if (!_stats.TryGetValue(exeName.Trim(), out var r)) return null;
            return JsonSerializer.Deserialize<GamePerfRecord>(JsonSerializer.Serialize(r, JsonOpts), JsonOpts);
        }
    }

    public int ComputeConsistencyScore(GamePerfRecord r) => DiagnoseGame(r).Score;

    public bool IsGameCurrentlyActive()
    {
        lock (_lock) return _latest.IsGameActive;
    }

    public object ImportHwInfoCsvLog(string csvPath) => _perf.ImportHwInfoCsvLog(csvPath);

    public object ImportCapFrameXCaptures() => ImportCapFrameXCapturesCore(emitToastOnNewCapture: false);

    private object ImportCapFrameXCapturesCore(bool emitToastOnNewCapture)
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), @"CapFrameX\Captures");
        if (!Directory.Exists(dir))
            return new { ok = false, imported = 0, message = $"CapFrameX Captures folder not found: {dir}" };

        int imported = 0, enriched = 0;
        string? latestGameName = null;
        GamePerfSession? latestImportedSession = null;
        foreach (var file in Directory.EnumerateFiles(dir, "*.json").OrderByDescending(File.GetLastWriteTimeUtc).Take(60))
        {
            try
            {
                string rawJson;
                using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs, Encoding.UTF8))
                {
                    rawJson = sr.ReadToEnd();
                }
                using var doc = JsonDocument.Parse(rawJson);
                var root = doc.RootElement;
                string infoProc = "";
                string dateStr = File.GetLastWriteTime(file).ToString("yyyy-MM-dd HH:mm");
                string api = "";
                if (root.TryGetProperty("Info", out var info))
                {
                    if (info.TryGetProperty("ProcessName", out var pn)) infoProc = pn.GetString() ?? "";
                    if (info.TryGetProperty("CreationDate", out var cd) && !string.IsNullOrWhiteSpace(cd.GetString()))
                        dateStr = cd.GetString()!.Replace("T", " ").Split('.')[0];
                    if (info.TryGetProperty("ApiInfo", out var ap2)) api = ap2.GetString() ?? "";
                    else if (info.TryGetProperty("APIInfo", out var ap)) api = ap.GetString() ?? "";
                }
                if (string.IsNullOrWhiteSpace(infoProc)) continue;
                string exe = infoProc.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? infoProc : $"{infoProc}.exe";

                var msList = new List<double>();
                var gpuLoads = new List<double>();
                double durSec = 0;
                if (root.TryGetProperty("Runs", out var runs) && runs.ValueKind == JsonValueKind.Array)
                {
                    foreach (var run in runs.EnumerateArray())
                    {
                        if (run.TryGetProperty("CaptureData", out var cd))
                        {
                            if (cd.TryGetProperty("MsBetweenPresents", out var mbp) && mbp.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var v in mbp.EnumerateArray())
                                {
                                    if (v.ValueKind == JsonValueKind.Number)
                                    {
                                        double ms = v.GetDouble();
                                        if (ms > 0.2 && ms < 2000) { msList.Add(ms); durSec += ms / 1000.0; }
                                    }
                                }
                            }
                            if (cd.TryGetProperty("GpuLoad", out var gl) && gl.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var v in gl.EnumerateArray())
                                    if (v.ValueKind == JsonValueKind.Number) gpuLoads.Add(v.GetDouble());
                            }
                        }
                    }
                }
                if (msList.Count < 30) continue;

                var m = ComputeMetrics(msList, Math.Max(1.0, durSec));
                double avgGpuLoad = gpuLoads.Count > 0 ? Math.Round(gpuLoads.Average(), 1) : 0;
                double spikeThresh = Math.Max(22.0, m.avgMs * 2.2);
                int earlySp = 0, totalSp = 0;
                double elapsed = 0;
                foreach (var ms in msList)
                {
                    elapsed += ms / 1000.0;
                    if (ms > spikeThresh) { totalSp++; if (elapsed <= 60.0) earlySp++; }
                }
                double earlyPct = totalSp > 0 ? Math.Round(100.0 * earlySp / totalSp, 0) : 0;

                var pcts = ComputePercentilesMs(msList);
                var sess = new GamePerfSession
                {
                    Date = dateStr, Source = "capframex", Api = api,
                    DurationSec = Math.Round(durSec, 1), Frames = msList.Count,
                    AvgFps = m.avgFps, Low1Fps = m.low1Fps, Low01Fps = m.low01Fps,
                    MinFps = m.minFps, MaxFps = m.maxFps, AvgFrameMs = m.avgMs,
                    P50Ms = pcts.p50, P95Ms = pcts.p95, P99Ms = m.p99Ms, P999Ms = pcts.p999,
                    Stutters = m.stutters, StuttersPerMin = m.stuttersPerMin,
                    AvgGpuUtil = avgGpuLoad, EarlySpikePct = earlyPct,
                    FrameTimelineMs = DownsampleTimeline(msList, 120),
                    Bottleneck = ClassifyBottleneck(m.avgFps, m.low1Fps, avgGpuLoad, 0, 0, 0, 0, 0, 0)
                };
                StampActiveRigAndGameConfig(sess, exe);

                lock (_lock)
                {
                    if (!_stats.TryGetValue(exe, out var rec))
                    {
                        rec = new GamePerfRecord { ExeName = exe, GameName = PrettyGameName(exe), Api = api };
                        _stats[exe] = rec;
                    }
                    var dup = rec.Sessions.FirstOrDefault(s => s.Date == sess.Date && s.Frames == sess.Frames);
                    if (dup != null)
                    {
                        bool changed = false;
                        if (string.IsNullOrEmpty(dup.Api) && !string.IsNullOrEmpty(api)) { dup.Api = api; changed = true; }
                        if (dup.AvgGpuUtil <= 0 && avgGpuLoad > 0) { dup.AvgGpuUtil = avgGpuLoad; changed = true; }
                        if (string.IsNullOrEmpty(dup.Bottleneck) && !string.IsNullOrEmpty(sess.Bottleneck)) { dup.Bottleneck = sess.Bottleneck; changed = true; }
                        if (changed) { RecomputeRecordAggregates(rec); enriched++; }
                        continue;
                    }
                    MergeSession(rec, sess, _cfg.HotspotWarningC);
                    if (latestImportedSession == null)
                    {
                        latestImportedSession = sess;
                        latestGameName = rec.GameName;
                    }
                    imported++;
                }
            }
            catch { }
        }
        SaveStats();
        if (emitToastOnNewCapture && imported > 0 && latestImportedSession != null && !_headless && !PcProfileManager.PortableIsolatedMode)
        {
            try
            {
                string gTitle = string.IsNullOrWhiteSpace(latestGameName) ? "Game Capture" : latestGameName!;
                LiveEventBus.Emit(
                    category: "action_applied",
                    title: $"CapFrameX Capture Imported: {gTitle}",
                    summary: $"AVG {F1(latestImportedSession.AvgFps)} FPS • 1% Low {F1(latestImportedSession.Low1Fps)} FPS • 0.1% Low {F1(latestImportedSession.Low01Fps)} FPS",
                    severity: "success",
                    details: new[]
                    {
                        $"Game: {gTitle}{(string.IsNullOrWhiteSpace(latestImportedSession.Api) ? "" : $" ({latestImportedSession.Api})")}",
                        $"AVG: {F1(latestImportedSession.AvgFps)} FPS • 1% Low: {F1(latestImportedSession.Low1Fps)} FPS • 0.1% Low: {F1(latestImportedSession.Low01Fps)} FPS",
                        $"Duration: {latestImportedSession.DurationSec:0.0}s ({latestImportedSession.Frames} frames) • P99: {F2(latestImportedSession.P99Ms)} ms"
                    },
                    refreshTargets: new[] { "perf", "dashboard" },
                    jumpTarget: new LiveEventJumpTarget { Tab = "tab-perf", Label = "Open Telemetry" },
                    source: "CapFrameX Auto-Import");
            }
            catch { }
        }
        return new
        {
            ok = true,
            imported,
            enriched,
            message = imported > 0
                ? $"Imported {imported} CapFrameX capture(s) into Game Performance Analyzer."
                : (enriched > 0 ? $"Enriched {enriched} existing capture(s) with API & GPU load telemetry." : "No new CapFrameX captures to import.")
        };
    }

    private static string F1(double v) => v.ToString("0.0", CultureInfo.InvariantCulture);
    private static string F2(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);

    internal static (int Score, string Tier, List<string> Issues, List<string> Recommendations) DiagnoseGame(
        GamePerfRecord g,
        (bool HasRtssVrrCap, int PrimaryCap, string CapSummary, bool FixAppliedAfterLastRun, string LatestFixAt)? fixOpt = null)
    {
        var fix = fixOpt ?? InspectLiveGameFixState(g.ExeName, g.LastPlayed);
        var issues = new List<string>();
        var recs = new List<string>();

        // Detect isolated exit/map-load freeze skew: when StuttersPerMin <= 0.8 (virtually zero gameplay stutters)
        // and P99 frame time (99th percentile) is >= 1.8x faster than raw 1% Low mean (caused by 1-3 exit/load freezes like MinFps < 10),
        // blend with P99 FPS so a single round-load or Alt+F4 pause doesn't falsely score a smooth 300 FPS session at 14/100.
        double effectiveLow1 = g.Low1Fps;
        bool hadIsolatedLoadStallSkew = false;
        if (g.AvgFps >= 90 && g.StuttersPerMin <= 0.8 && g.P99Ms > 0.5 && g.MinFps > 0 && g.MinFps < 12.0)
        {
            double p99Fps = 1000.0 / g.P99Ms;
            if (p99Fps >= g.Low1Fps * 1.75)
            {
                effectiveLow1 = Math.Round(Math.Max(g.Low1Fps, p99Fps), 1);
                hadIsolatedLoadStallSkew = true;
            }
        }

        double ratio = g.AvgFps > 0 ? effectiveLow1 / g.AvgFps : 1.0;
        double score = Math.Clamp(ratio * 100.0, 0, 100);
        if (g.StuttersPerMin > 1.0) score -= Math.Min(35, g.StuttersPerMin * 3.0);
        if (g.WheaTotal > 0) score -= 40;
        if (g.PeakGpuHotSpot >= 98) score -= 10;
        if (g.PeakCpuTemp >= 90) score -= 8;
        int finalScore = (int)Math.Round(Math.Clamp(score, 0, 100));

        if (ratio < 0.55)
        {
            string rawNote = hadIsolatedLoadStallSkew
                ? $"Uncapped frame-rate swing ({F1(g.Low1Fps)} raw 1% Low / {F1(effectiveLow1)} P99 FPS vs {F1(g.AvgFps)} AVG; {F1(g.StuttersPerMin)} stutters/m)"
                : $"Severe 1% Low drop ({F1(g.Low1Fps)} vs {F1(g.AvgFps)} AVG = {Math.Round((g.Low1Fps / Math.Max(1, g.AvgFps)) * 100)}%)";
            issues.Add(rawNote);
            if (fix.HasRtssVrrCap)
            {
                recs.Add(fix.FixAppliedAfterLastRun
                    ? $"✓ RTSS VRR Cap ({fix.CapSummary}) is ALREADY active (applied after these older runs) — click 'Reset Pre-Fix Score' or play 1 match to record your new score!"
                    : $"RTSS VRR Cap ({fix.CapSummary}) is active — close heavy background browser tabs/overlays if dips occur during map loads.");
            }
            else
            {
                recs.Add("Click '1-Click Fix Game' below to lock display-aware RTSS VRR cap (230 / 460 / 116 FPS) and eliminate uncapped CPU frame swings.");
            }
        }
        else if (ratio < 0.72)
        {
            issues.Add($"Moderate frame-time dips ({F1(effectiveLow1)} 1% Low vs {F1(g.AvgFps)} AVG)");
            recs.Add(fix.HasRtssVrrCap
                ? $"RTSS VRR Cap ({fix.CapSummary}) configured — verify Shader Pre-Caching & close heavy background browser tabs."
                : "Click '1-Click Fix Game' to lock a steady RTSS VRR FPS cap slightly below refresh rate.");
        }
        if (g.StuttersPerMin >= 4.0)
        {
            issues.Add($"Frequent stutter spikes ({F1(g.StuttersPerMin)}/min, P99 {F2(g.P99Ms)} ms)");
            recs.Add("Test disabling VRAM Fast Timing / heavy overlays and verify DXVK/shader cache health.");
        }
        if (g.PeakCpuTemp >= 88)
        {
            issues.Add($"High CPU peak ({F1(g.PeakCpuTemp)} °C)");
            recs.Add("Check CPU cooling and the limits specified for this processor.");
        }
        if (g.PeakGpuHotSpot >= 95 || g.PeakGpuMemTemp >= 94 || g.PeakGpuTemp >= 90)
        {
            static string Sensor(double t) => t>0 ? F1(t)+" °C" : "unavailable";
            issues.Add($"GPU temperature warning (GPU {Sensor(g.PeakGpuTemp)} / hotspot {Sensor(g.PeakGpuHotSpot)} / memory {Sensor(g.PeakGpuMemTemp)})");
            recs.Add("Pause load tests. Check all fans, cooling and airflow. Compare driver temperatures with readings from the same workload.");
        }
        if (g.WheaTotal > 0)
        {
            issues.Add($"{g.WheaTotal} WHEA hardware error(s) recorded");
            recs.Add("Review the Windows hardware event and verify the affected device before tuning.");
        }
        if (g.AvgFps > 0 && g.AvgFps < 55)
        {
            issues.Add($"Low average framerate ({F1(g.AvgFps)} FPS)");
            if (g.PeakGpuHotSpot < 95 && g.PeakGpuTemp < 90 && g.PeakGpuMemTemp < 94 && g.WheaTotal == 0 && g.PeakCpuTemp < 88)
                recs.Add("Check engine limits and frame caps first. Compare the same scene with quality upscaling if supported.");
        }
        if (issues.Count == 0)
            recs.Add("No issues flagged in the recorded metrics. Missing readings remain unverified.");

        string tier = g.PeakGpuHotSpot >= 95 || g.PeakGpuTemp >= 90 || g.PeakGpuMemTemp >= 94 || g.WheaTotal > 0
            ? "Check hardware" : finalScore >= 80 ? "Smooth" : (finalScore >= 60 ? "Minor Dips" : "Problematic");
        return (finalScore, tier, issues, recs);
    }

    private static string ClassifyBottleneck(double avgFps, double low1Fps, double avgGpuUtil, double peakCpuTemp, double peakGpuHs, double peakGpuMem, double maxThermPct, double maxPptPct, double maxTdcPct)
    {
        if (maxThermPct >= 98 || peakCpuTemp >= 90 || peakGpuHs >= 100 || peakGpuMem >= 98) return "Thermal-Limited";
        if (maxPptPct >= 99 || maxTdcPct >= 99) return "Power-Limited";
        if (avgGpuUtil >= 93) return "GPU-Bound";
        if (avgGpuUtil > 5 && avgGpuUtil < 84)
            return low1Fps > 0 && avgFps > 0 && (low1Fps / avgFps) < 0.72 ? "CPU / Engine-Bound" : "CPU / Cap-Limited";
        return avgFps > 0 && low1Fps > 0 && (low1Fps / avgFps) < 0.70 ? "Frame-Pacing Dips" : "Balanced";
    }

    private static void RecomputeRecordAggregates(GamePerfRecord rec)
    {
        if (rec.Sessions.Count == 0) return;
        var latestApi = rec.Sessions.LastOrDefault(x => !string.IsNullOrWhiteSpace(x.Api))?.Api;
        if (!string.IsNullOrWhiteSpace(latestApi)) rec.Api = latestApi;
        rec.AvgFps = Math.Round(rec.Sessions.Average(x => x.AvgFps), 1);
        rec.Low1Fps = Math.Round(rec.Sessions.Average(x => x.Low1Fps), 1);
        rec.Low01Fps = Math.Round(rec.Sessions.Average(x => x.Low01Fps), 1);
        rec.MinFps = Math.Round(rec.Sessions.Min(x => x.MinFps), 1);
        rec.MaxFps = Math.Round(rec.Sessions.Max(x => x.MaxFps), 1);
        rec.AvgFrameMs = Math.Round(rec.Sessions.Average(x => x.AvgFrameMs), 2);
        rec.P99Ms = Math.Round(rec.Sessions.Average(x => x.P99Ms), 2);
        rec.StuttersPerMin = Math.Round(rec.Sessions.Average(x => x.StuttersPerMin), 1);
        rec.PeakCpuTemp = rec.Sessions.Max(x => x.PeakCpuTemp);
        rec.PeakGpuTemp = rec.Sessions.Max(x => x.PeakGpuTemp);
        rec.PeakGpuHotSpot = rec.Sessions.Max(x => x.PeakGpuHotSpot);
        rec.PeakGpuMemTemp = rec.Sessions.Max(x => x.PeakGpuMemTemp);
        var pptRuns = rec.Sessions.Where(x => x.AvgCpuPpt > 0).ToList();
        rec.AvgCpuPpt = pptRuns.Count > 0 ? Math.Round(pptRuns.Average(x => x.AvgCpuPpt), 1) : 0;
        var gpuPwrRuns = rec.Sessions.Where(x => x.AvgGpuPower > 0).ToList();
        rec.AvgGpuPower = gpuPwrRuns.Count > 0 ? Math.Round(gpuPwrRuns.Average(x => x.AvgGpuPower), 1) : 0;
        var gpuUtilRuns = rec.Sessions.Where(x => x.AvgGpuUtil > 0).ToList();
        rec.AvgGpuUtil = gpuUtilRuns.Count > 0 ? Math.Round(gpuUtilRuns.Average(x => x.AvgGpuUtil), 1) : 0;
        var cpuUtilRuns = rec.Sessions.Where(x => x.AvgCpuUtil > 0).ToList();
        rec.AvgCpuUtil = cpuUtilRuns.Count > 0 ? Math.Round(cpuUtilRuns.Average(x => x.AvgCpuUtil), 1) : 0;
        rec.MaxPptLimitPct = rec.Sessions.Max(x => x.MaxPptLimitPct);
        rec.MaxTdcLimitPct = rec.Sessions.Max(x => x.MaxTdcLimitPct);
        rec.MaxEdcLimitPct = rec.Sessions.Max(x => x.MaxEdcLimitPct);
        rec.MaxThermalLimitPct = rec.Sessions.Max(x => x.MaxThermalLimitPct);
        var spRuns = rec.Sessions.Where(x => x.EarlySpikePct > 0).ToList();
        rec.EarlySpikePct = spRuns.Count > 0 ? Math.Round(spRuns.Average(x => x.EarlySpikePct), 0) : 0;
        rec.Bottleneck = ClassifyBottleneck(rec.AvgFps, rec.Low1Fps, rec.AvgGpuUtil, rec.PeakCpuTemp, rec.PeakGpuHotSpot, rec.PeakGpuMemTemp, rec.MaxThermalLimitPct, rec.MaxPptLimitPct, rec.MaxTdcLimitPct);
        var lastBg = rec.Sessions.LastOrDefault(x => x.TopBgProcesses != null && x.TopBgProcesses.Count > 0)?.TopBgProcesses;
        if (lastBg != null) rec.TopBgProcesses = new List<string>(lastBg);
    }

    internal static void MergeSession(GamePerfRecord rec, GamePerfSession s, int warning = 98)
    {
        if (string.IsNullOrWhiteSpace(s.SessionId))
            s.SessionId = Guid.NewGuid().ToString("N")[..12];
        rec.Sessions.Add(s);
        // Keep comparison runs, warnings and the newest recording available for review.
        // With 25 or more pinned runs only one unconfirmed recording is retained.
        while (rec.Sessions.Count > 25)
        {
            int oldest=rec.Sessions.FindIndex(x=>!KeepEvidence(x, warning));
            if(oldest<0 || oldest==rec.Sessions.Count-1)break;
            rec.Sessions.RemoveAt(oldest);
        }
        rec.TotalSessions++;
        rec.TotalPlaySec = Math.Round(rec.TotalPlaySec + s.DurationSec, 1);
        rec.LastPlayed = s.Date;
        rec.WheaTotal += s.WheaDelta;
        RecomputeRecordAggregates(rec);
    }

    public static (double p50, double p95, double p99, double p999) ComputePercentilesMs(IReadOnlyList<double> ms)
    {
        if (ms == null || ms.Count == 0) return (0, 0, 0, 0);
        var asc = ms.OrderBy(x => x).ToList();
        double Pick(double q) => Math.Round(asc[Math.Clamp((int)Math.Ceiling(asc.Count * q)-1, 0, asc.Count - 1)], 2);
        return (Pick(0.50), Pick(0.95), Pick(0.99), Pick(0.999));
    }

    public static List<double> DownsampleTimeline(IReadOnlyList<double> src, int maxPoints = 120)
    {
        if (src == null || src.Count == 0) return new List<double>();
        if (src.Count <= maxPoints) return src.Select(x => Math.Round(x, 2)).ToList();
        var outList = new List<double>(maxPoints);
        double step = (double)src.Count / maxPoints;
        for (int i = 0; i < maxPoints; i++)
        {
            int start = (int)Math.Floor(i * step);
            int end = Math.Min(src.Count, Math.Max(start + 1, (int)Math.Floor((i + 1) * step)));
            double sum = 0;
            for (int j = start; j < end; j++) sum += src[j];
            outList.Add(Math.Round(sum / (end - start), 2));
        }
        return outList;
    }

    public static List<double> FilterTeardownAndLoadFreezeFrames(IReadOnlyList<double> frames, out int removedFreezes)
    {
        removedFreezes = 0;
        if (frames == null || frames.Count < 180) return frames?.ToList() ?? new List<double>();

        // 1) Trim final ~1.2s of window teardown / Alt+F4 / Alt+Tab focus-loss frames when buffer covers >= 10s
        double totalMs = 0;
        for (int i = 0; i < frames.Count; i++) totalMs += frames[i];
        int endExclusive = frames.Count;
        if (totalMs >= 10_000.0)
        {
            double tailAccMs = 0;
            while (endExclusive > 150 && tailAccMs < 1200.0)
            {
                tailAccMs += frames[endExclusive - 1];
                endExclusive--;
            }
        }

        // 2) Compute rough median sample to confirm smooth 3D gameplay (< 16.7 ms = > 60 FPS)
        int step = Math.Max(1, endExclusive / 128);
        var sample = new List<double>(130);
        for (int i = 0; i < endExclusive; i += step) sample.Add(frames[i]);
        sample.Sort();
        double medianMs = sample[sample.Count / 2];
        if (medianMs >= 16.7)
            return frames.Take(endExclusive).ToList();

        // Only strip isolated >= 180 ms (< 5.5 FPS) non-rendering map-load freezes when they represent < 0.5% of frames
        int extremeCount = 0;
        for (int i = 0; i < endExclusive; i++)
            if (frames[i] >= 180.0) extremeCount++;

        bool stripIsolatedLoadFreezes = extremeCount > 0 && extremeCount <= Math.Max(2, endExclusive / 200);
        var clean = new List<double>(endExclusive);
        for (int i = 0; i < endExclusive; i++)
        {
            double v = frames[i];
            if (stripIsolatedLoadFreezes && v >= 180.0)
            {
                removedFreezes++;
                continue;
            }
            clean.Add(v);
        }
        return clean.Count >= 90 ? clean : frames.Take(endExclusive).ToList();
    }

    public static List<double> TrimWarmupFrames(IReadOnlyList<double> rawMs, double warmupSeconds, out bool trimmed)
    {
        trimmed = false;
        if (rawMs == null || rawMs.Count < 240) return rawMs?.ToList() ?? new List<double>();
        double totalSec = rawMs.Sum() / 1000.0;
        if (totalSec < warmupSeconds + 15.0) return rawMs.ToList();
        double accSec = 0;
        int idx = 0;
        while (idx < rawMs.Count - 120 && accSec < warmupSeconds)
        {
            accSec += rawMs[idx] / 1000.0;
            idx++;
        }
        if (idx > 10)
        {
            trimmed = true;
            return rawMs.Skip(idx).ToList();
        }
        return rawMs.ToList();
    }

    private static (double avgFps, double low1Fps, double low01Fps, double minFps, double maxFps, double avgMs, double p99Ms, int stutters, double stuttersPerMin) ComputeMetrics(List<double> ms, double durSec)
    {
        if (ms.Count == 0) return (0, 0, 0, 0, 0, 0, 0, 0, 0);
        double avgMs = ms.Average();
        double avgFps = avgMs > 0 ? 1000.0 / avgMs : 0;
        var sorted = ms.OrderByDescending(x => x).ToList(); // worst (longest) frames first
        int n1 = Math.Max(1, (int)Math.Ceiling(sorted.Count * 0.01));
        int n01 = Math.Max(1, (int)Math.Ceiling(sorted.Count * 0.001));
        double avg1Ms = sorted.Take(n1).Average();
        double avg01Ms = sorted.Take(n01).Average();
        double minFps = sorted[0] > 0 ? 1000.0 / sorted[0] : 0;
        double maxFps = sorted[^1] > 0 ? 1000.0 / sorted[^1] : 0;
        double p99Ms = sorted[Math.Clamp((int)(sorted.Count * 0.01), 0, sorted.Count - 1)];
        double spikeThresh = Math.Max(22.0, avgMs * 2.2);
        int stutters = ms.Count(x => x > spikeThresh);
        double spm = durSec >= 2.0 ? stutters / (durSec / 60.0) : 0;
        return (
            Math.Round(avgFps, 1), Math.Round(avg1Ms > 0 ? 1000.0 / avg1Ms : 0, 1),
            Math.Round(avg01Ms > 0 ? 1000.0 / avg01Ms : 0, 1),
            Math.Round(minFps, 1), Math.Round(maxFps, 1),
            Math.Round(avgMs, 2), Math.Round(p99Ms, 2),
            stutters, Math.Round(spm, 1)
        );
    }

    private string _lastGameExe="";
    private int _lastGamePid;
    private string _backgroundGame="";
    private long _backgroundCheck;
    private int _lastMeasuredPid;
    private bool _fromPm;
    internal static string PrettyGameName(string exe)
    {
        if(exe.Equals("LOP-Win64-Shipping.exe",StringComparison.OrdinalIgnoreCase))return "Lies of P";
        if(exe.Equals("bms.exe",StringComparison.OrdinalIgnoreCase))return "Black Mesa";
        string n = Path.GetFileNameWithoutExtension(exe);
        n = n.Replace("-Win64-Shipping", "", StringComparison.OrdinalIgnoreCase)
             .Replace("_x64", "", StringComparison.OrdinalIgnoreCase)
             .Replace("_Win64", "", StringComparison.OrdinalIgnoreCase)
             .Replace('_', ' ');
        return n.Length > 0 ? n : exe;
    }

    // Running processes are context only. Never transfer their frames into a foreground session.
    private string BackgroundGame(List<string> vram,List<string> ram,long tick)
    {
        if(tick<_backgroundCheck)return _backgroundGame;
        _backgroundCheck=tick+1800;
        _backgroundGame="";
        try
        {
            var snap=ActiveProcessSnapshotService.Shared.GetSnapshot(800);
        string previous=Path.GetFileNameWithoutExtension(_lastGameExe);
        var hints=vram.Concat(ram).Select(x=>x.LastIndexOf(' ')>0?x[..x.LastIndexOf(' ')]:x)
            .Prepend(previous).Where(x=>x.Length>0).Distinct(StringComparer.OrdinalIgnoreCase);
            foreach(var hint in hints)
            foreach(var pair in snap.PidsByStem)
            {
                if(!pair.Key.Equals(hint,StringComparison.OrdinalIgnoreCase) && !(hint.Length==18 && pair.Key.StartsWith(hint,StringComparison.OrdinalIgnoreCase)))continue;
                if(!IsGameExe(pair.Key+".exe"))continue;
                foreach(var pid in pair.Value)
                {
                if(hint.Equals(previous,StringComparison.OrdinalIgnoreCase) && pid!=_lastGamePid)continue;
                    var path=TryQueryProcessImagePathFast(pid);
                    if(string.IsNullOrEmpty(path) || !IsExecutableInsideInstalledGameVault(path,Path.GetFileName(path)))continue;
                    return _backgroundGame=PrettyGameName(Path.GetFileName(path));
                }
            }
        }
        catch(Exception ex) when(ex is IOException or ArgumentException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) {}
        return "";
    }

    private static string DecodeApi(uint flags) => (flags & 0xFFFF) switch
    {
        1 => "OGL", 2 => "DDraw", 3 => "DX8", 4 => "DX9", 5 => "DX9Ex",
        6 => "DX10", 7 => "DX11", 8 => "DX12", 9 => "DX12AFR", 10 => "Vulkan",
        _ => ""
    };

    internal static bool IsGameExe(string exeName)
    {
        if (string.IsNullOrWhiteSpace(exeName)) return false;
        string stem = Path.GetFileNameWithoutExtension(exeName);
        if (NonGameExes.Contains(stem) || NonGameExes.Contains(exeName)) return false;
        foreach (var tok in NonGameInstallerOrHelperTokens)
        {
            if (stem.Contains(tok, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    internal static string? TryQueryProcessImagePathFast(int pid)
    {
        if (pid <= 0) return null;
        IntPtr hProc = IntPtr.Zero;
        try
        {
            hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc != IntPtr.Zero)
            {
                var sb = new StringBuilder(1024);
                int cap = sb.Capacity;
                if (QueryFullProcessImageNameW(hProc, 0, sb, ref cap) && cap > 0)
                    return sb.ToString(0, cap);
            }
        }
        catch { }
        finally
        {
            if (hProc != IntPtr.Zero) CloseHandle(hProc);
        }
        return null;
    }

    private bool IsExecutableInsideInstalledGameVault(string fullExePath, string exeName)
    {
        if (string.IsNullOrWhiteSpace(fullExePath) || !IsGameExe(exeName)) return false;

        string normPath;
        try { normPath = Path.GetFullPath(fullExePath); }
        catch { normPath = fullExePath.Replace('/', '\\'); }

        // Strictly exclude Windows / System32 / Temp / GameTools internal tooling folders
        string winDir = UniversalPlatformResolver.WindowsDir.TrimEnd('\\') + "\\";
        string sysDir = UniversalPlatformResolver.System32Dir.TrimEnd('\\') + "\\";
        string tempDir = Path.GetTempPath().TrimEnd('\\') + "\\";
        if (normPath.StartsWith(winDir, StringComparison.OrdinalIgnoreCase)
            || normPath.StartsWith(sysDir, StringComparison.OrdinalIgnoreCase)
            || normPath.StartsWith(tempDir, StringComparison.OrdinalIgnoreCase))
            return false;

        string gtDir = (ProcessRunner.GameToolsDir ?? "").TrimEnd('\\');
        if (!string.IsNullOrEmpty(gtDir) && normPath.StartsWith(gtDir + "\\", StringComparison.OrdinalIgnoreCase))
        {
            string relGt = normPath[(gtDir.Length + 1)..];
            if (!relGt.StartsWith("Games\\", StringComparison.OrdinalIgnoreCase)
                && !relGt.StartsWith("Spiele\\", StringComparison.OrdinalIgnoreCase)
                && !relGt.StartsWith("Emulators\\", StringComparison.OrdinalIgnoreCase))
                return false;
        }

        lock (_lock)
        {
            if (_stats.ContainsKey(exeName)) return true;
        }

        var prof = PcProfileManager.Current;

        static bool StartsWithDir(string filePath, string? dirCandidate)
        {
            if (string.IsNullOrWhiteSpace(dirCandidate)) return false;
            string clean = UniversalPlatformResolver.ExpandPortableTokens(dirCandidate).Trim().TrimEnd('\\', '/');
            if (clean.Length <= 3) return false; // skip bare drive root
            return filePath.StartsWith(clean + "\\", StringComparison.OrdinalIgnoreCase);
        }

        foreach (var vault in prof.AllGameVaults())
        {
            if (StartsWithDir(normPath, vault)) return true;
        }
        foreach (var emu in prof.EmulatorRoots)
        {
            if (StartsWithDir(normPath, emu)) return true;
        }
        if (StartsWithDir(normPath, prof.NucleusCoopDir)) return true;

        // Steam, Epic, GOG, Xbox, EA, Ubisoft & standard game library path markers
        string steamCommon = Path.Combine(UniversalPlatformResolver.ResolveSteamRoot(prof.SteamRoot), @"steamapps\common");
        if (StartsWithDir(normPath, steamCommon)) return true;

        string[] storeFolderMarkers =
        {
            @"\steamapps\common\",
            @"\Epic Games\",
            @"\GOG Games\",
            @"\GOG Galaxy\Games\",
            @"\XboxGames\",
            @"\EA Games\",
            @"\Origin Games\",
            @"\Ubisoft Game Launcher\games\",
            @"\Games\",
            @"\Spiele\"
        };
        foreach (var marker in storeFolderMarkers)
        {
            if (normPath.Contains(marker, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        // Check up to 3 parent folders (without hitting Sleeping HDDs or bare drive roots) for unmistakable game engine/store markers
        if (!UniversalPlatformResolver.ShouldSkipSleepingStorage(normPath, prof))
        {
            try
            {
                string? cur = Path.GetDirectoryName(normPath);
                for (int depth = 0; depth < 3 && !string.IsNullOrEmpty(cur); depth++)
                {
                    string root = Path.GetPathRoot(cur) ?? "";
                    if (cur.TrimEnd('\\').Equals(root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                        break;

                    if (File.Exists(Path.Combine(cur, "UnityPlayer.dll"))
                        || File.Exists(Path.Combine(cur, "steam_api64.dll"))
                        || File.Exists(Path.Combine(cur, "steam_api.dll"))
                        || Directory.Exists(Path.Combine(cur, ".egstore"))
                        || Directory.Exists(Path.Combine(cur, @"Engine\Binaries"))
                        || Directory.EnumerateFiles(cur, "goggame-*.info", SearchOption.TopDirectoryOnly).Any())
                    {
                        return true;
                    }
                    cur = Path.GetDirectoryName(cur);
                }
            }
            catch { }
        }

        return false;
    }

    private (bool isGame, int pid, string exeName) DetectWin32ForegroundVaultGame()
    {
        try
        {
            IntPtr hWnd = GetForegroundWindow();
            if (hWnd == IntPtr.Zero) return (false, 0, "");
            _ = GetWindowThreadProcessId(hWnd, out uint rawPid);
            int pid = (int)rawPid;
            if (pid <= 4 || pid == Environment.ProcessId) return (false, 0, "");

            if (pid == _lastFgCheckedPid && (DateTime.UtcNow - _lastFgCheckedUtc).TotalSeconds < 8)
                return (_lastFgWasVaultGame, _lastFgWasVaultGame ? pid : 0, _lastFgWasVaultGame ? _lastFgExeName : "");

            string? fullPath = TryQueryProcessImagePathFast(pid);
            string exeName = !string.IsNullOrWhiteSpace(fullPath) ? Path.GetFileName(fullPath) : "";
            if (string.IsNullOrEmpty(exeName) && ProcessRunner.IsProcessRunningFast(pid))
            {
                var snap = ActiveProcessSnapshotService.Shared.GetSnapshot(800);
                foreach (var kv in snap.PidsByStem)
                {
                    if (kv.Value.Contains(pid))
                    {
                        exeName = kv.Key + ".exe";
                        break;
                    }
                }
            }

            bool isVaultGame = !string.IsNullOrWhiteSpace(fullPath) && IsExecutableInsideInstalledGameVault(fullPath, exeName);
            _lastFgCheckedPid = pid;
            _lastFgWasVaultGame = isVaultGame;
            _lastFgExeName = isVaultGame ? exeName : "";
            _lastFgCheckedUtc = DateTime.UtcNow;

            return (isVaultGame, isVaultGame ? pid : 0, isVaultGame ? exeName : "");
        }
        catch
        {
            return (false, 0, "");
        }
    }

    [GeneratedRegex(@"\APresentMon(?:-[0-9]+\.[0-9]+(?:\.[0-9]+){0,2}-x64)?\.exe\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PresentMonCliName();
    internal static bool IsPresentMonCli(string path) =>
        !string.IsNullOrWhiteSpace(path) && PresentMonCliName().IsMatch(Path.GetFileName(path));

    private string ResolvePresentMonExe(bool recheckMissing=false)
    {
        var cached=_cachedPresentMonExe;
        if (cached != null && (DateTime.UtcNow - _lastPresentMonResolveUtc).TotalMinutes < 5 &&
            (cached.Length==0 ? !recheckMissing : IsPresentMonCli(cached) && File.Exists(cached)))
            return cached;

        _lastPresentMonResolveUtc = DateTime.UtcNow;
        string[] directCandidates =
        {
            Path.Combine(ProcessRunner.GameToolsDir, @"SystemState\GameTools-Tune\fpswatch\PresentMon-2.6.0-x64.exe"),
            Path.Combine(PcProfileManager.Current.ResolveSystemStateDir(), @"GameTools-Tune\fpswatch\PresentMon-2.6.0-x64.exe"),
            Path.Combine(ProcessRunner.GameToolsDir, @"tools\PresentMon\PresentMon.exe")
        };
        foreach (var cand in directCandidates)
        {
            if (File.Exists(cand))
            {
                _cachedPresentMonExe = cand;
                return cand;
            }
        }

        foreach (var searchDir in new[]
        {
            Path.Combine(ProcessRunner.GameToolsDir, @"SystemState\GameTools-Tune\fpswatch"),
            Path.Combine(PcProfileManager.Current.ResolveSystemStateDir(), @"GameTools-Tune\fpswatch"),
            Path.Combine(ProcessRunner.GameToolsDir, "tools")
        })
        {
            try
            {
                if (Directory.Exists(searchDir))
                {
                    var found = Directory.EnumerateFiles(searchDir, "PresentMon*.exe", SearchOption.AllDirectories)
                        .FirstOrDefault(IsPresentMonCli);
                    if (!string.IsNullOrEmpty(found))
                    {
                        _cachedPresentMonExe = found;
                        return found;
                    }
                }
            }
            catch { }
        }

        var candidate = UniversalPlatformResolver.FindViaPackageManagersAndPath("PresentMon.exe", "*PresentMon*");
        _cachedPresentMonExe = candidate!=null && IsPresentMonCli(candidate) && File.Exists(candidate) ? candidate : "";
        return _cachedPresentMonExe;
    }

    private void EnsurePresentMonSampler(int gamePid)
    {
        if (_headless || gamePid <= 0 || DateTime.UtcNow < _presentMonBackoffUntilUtc || !ProcessRunner.IsProcessRunningFast(gamePid)) return;

        lock (_pmLock)
        {
            if (_presentMonProc != null)
            {
                bool exited = true;
                try { exited = !ProcessRunner.IsProcessRunningFast(_presentMonProc.Id) || _presentMonProc.HasExited; } catch { }
                if (!exited && _presentMonTargetPid == gamePid)
                    return;

                // If previous PresentMon exited rapidly with 0 frames while game PID was still running, degrade gracefully (no ETW rights)
                if (exited && _presentMonTargetPid == gamePid && _pmFramesObserved == 0
                    && (DateTime.UtcNow - _presentMonStartedUtc).TotalSeconds < 6.0)
                {
                    _presentMonBackoffUntilUtc = DateTime.UtcNow.AddMinutes(10);
                    if (!_presentMonLoggedDegraded)
                    {
                        _presentMonLoggedDegraded = true;
                        _runner.Log("Overlay", "PresentMon ETW FPS fallback requires Administrator or 'Performance Log Users' membership — continuing with Win32 Foreground Game Detection & GPU telemetry.");
                    }
                    StopPresentMonSamplerLocked();
                    return;
                }

                StopPresentMonSamplerLocked();
            }

            string pmExe = ResolvePresentMonExe();
            if (string.IsNullOrWhiteSpace(pmExe) || !File.Exists(pmExe))
            {
                _presentMonBackoffUntilUtc=DateTime.UtcNow.AddSeconds(30);
                return;
            }

            bool isV2Plus = pmExe.Contains("-2.", StringComparison.OrdinalIgnoreCase);
            if (!isV2Plus)
            {
                try { isV2Plus = FileVersionInfo.GetVersionInfo(pmExe).FileMajorPart >= 2; } catch { }
            }

            string noConsoleFlag = isV2Plus ? "--no_console_stats" : "--no_top";
            var psi = new ProcessStartInfo(pmExe)
            {
                Arguments = $"--process_id {gamePid} --output_stdout {noConsoleFlag} --terminate_on_proc_exit --session_name UCC_Overlay_PM",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            try
            {
                var proc = Process.Start(psi);
                if (proc == null) return;
                _presentMonProc = proc;
                _presentMonTargetPid = gamePid;
                _presentMonStartedUtc = DateTime.UtcNow;
                _pmFramesObserved = 0;
                _pmDetectedApi = "";
                _pmPendingFramesMs.Clear();
                _pmRollingWindowMs.Clear();
                _pmRollingGpuBusyMs.Clear();

                _ = Task.Run(() => ReadPresentMonStdoutLoopAsync(proc, gamePid));
                _ = Task.Run(async () =>
                {
                    try { _ = await proc.StandardError.ReadToEndAsync(); } catch { }
                });
            }
            catch
            {
                _presentMonBackoffUntilUtc = DateTime.UtcNow.AddMinutes(10);
            }
        }
    }

    private async Task ReadPresentMonStdoutLoopAsync(Process proc, int expectedPid)
    {
        int frameTimeCol = -1;
        int pidColumn = -1;
        int gpuBusyCol = -1;
        int runtimeCol = -1;
        try
        {
            while (!proc.HasExited)
            {
                string? line = await proc.StandardOutput.ReadLineAsync();
                if (line == null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;

                var cols = line.Split(',');
                if (frameTimeCol < 0)
                {
                    for (int i = 0; i < cols.Length; i++)
                    {
                        string h = cols[i].Trim().Trim('"');
                        if(h.Equals("ProcessID",StringComparison.OrdinalIgnoreCase))
                            pidColumn=i;
                        else if(h.Equals("MsBetweenPresents", StringComparison.OrdinalIgnoreCase) ||
                            frameTimeCol<0 && h.Equals("FrameTime",StringComparison.OrdinalIgnoreCase))
                        {
                            frameTimeCol = i;
                        }
                        else if (h.Equals("GPUBusy", StringComparison.OrdinalIgnoreCase)
                              || h.Equals("msGPUBusy", StringComparison.OrdinalIgnoreCase))
                        {
                            gpuBusyCol = i;
                        }
                        else if (h.Equals("PresentRuntime", StringComparison.OrdinalIgnoreCase)
                              || h.Equals("Runtime", StringComparison.OrdinalIgnoreCase))
                        {
                            runtimeCol = i;
                        }
                    }
                    continue;
                }

                if(!FrameTrial.ParseFrame(cols,pidColumn,frameTimeCol,expectedPid,out double ftMs))continue;

                double gpuBusyMs = 0;
                if (gpuBusyCol >= 0 && gpuBusyCol < cols.Length)
                    double.TryParse(cols[gpuBusyCol].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out gpuBusyMs);

                string apiRaw = (runtimeCol >= 0 && runtimeCol < cols.Length) ? cols[runtimeCol].Trim() : "";
                string apiPretty = apiRaw.ToUpperInvariant() switch
                {
                    "DXGI" => "DX12/DXGI",
                    "D3D9" => "DX9",
                    "VULKAN" => "Vulkan",
                    "OGL" or "OPENGL" => "OGL",
                    _ => apiRaw
                };

                lock (_pmLock)
                {
                    if (_presentMonTargetPid != expectedPid || !ReferenceEquals(_presentMonProc,proc)) break;
                    _pmFramesObserved++;
                    if (!string.IsNullOrEmpty(apiPretty)) _pmDetectedApi = apiPretty;
                    _pmPendingFramesMs.Enqueue(ftMs);
                    while (_pmPendingFramesMs.Count > 8192) _pmPendingFramesMs.Dequeue();
                    _pmRollingWindowMs.Enqueue(ftMs);
                    while (_pmRollingWindowMs.Count > 240) _pmRollingWindowMs.Dequeue();
                    if (gpuBusyMs > 0 && gpuBusyMs < 2000.0)
                    {
                        _pmRollingGpuBusyMs.Enqueue(gpuBusyMs);
                        while (_pmRollingGpuBusyMs.Count > 8192) _pmRollingGpuBusyMs.Dequeue();
                    }
                }
            }
        }
        catch { }
    }

    private (bool hasSample, double liveFps, double frameTimeMs, double low1Fps, double low01Fps, string api, List<double> newFramesMs) DrainPresentMonSample(int gamePid,List<double> gpuBusy)
    {
        var drained = new List<double>();
        List<double> windowSnap;
        string api;
        lock (_pmLock)
        {
            if (_presentMonTargetPid != gamePid || _pmPendingFramesMs.Count == 0 || _pmRollingWindowMs.Count == 0)
                return (false, 0, 0, 0, 0, "", drained);

            while (_pmPendingFramesMs.Count > 0)
                drained.Add(_pmPendingFramesMs.Dequeue());

            while (_pmRollingGpuBusyMs.TryDequeue(out var busy)) gpuBusy.Add(busy);
            windowSnap = _pmRollingWindowMs.ToList();
            api = _pmDetectedApi;
        }

        double recentAvgMs = windowSnap.TakeLast(60).Average();
        double liveFps = recentAvgMs > 0 ? 1000.0 / recentAvgMs : 0;
        double lastMs = windowSnap[^1];
        var sortedWorst = windowSnap.OrderByDescending(x => x).ToList();
        int n1 = Math.Max(1, (int)Math.Ceiling(sortedWorst.Count * 0.01));
        int n01 = Math.Max(1, (int)Math.Ceiling(sortedWorst.Count * 0.001));
        double low1 = sortedWorst.Take(n1).Average();
        double low01 = sortedWorst.Take(n01).Average();

        return (
            true,
            Math.Round(liveFps, 1),
            Math.Round(lastMs, 2),
            low1 > 0 ? Math.Round(1000.0 / low1, 1) : 0,
            low01 > 0 ? Math.Round(1000.0 / low01, 1) : 0,
            api,
            drained);
    }

    private void StopPresentMonSampler()
    {
        lock (_pmLock) StopPresentMonSamplerLocked();
    }

    private void StopPresentMonSamplerLocked()
    {
        var proc = _presentMonProc;
        _presentMonProc = null;
        _presentMonTargetPid = 0;
        _pmPendingFramesMs.Clear();
        _pmRollingWindowMs.Clear();
        _pmRollingGpuBusyMs.Clear();
        _pmDetectedApi = "";
        if (proc != null)
        {
            try { if (!proc.HasExited) proc.Kill(); } catch { }
            try { proc.Dispose(); } catch { }
        }
    }

    internal static bool NeedsFallback(bool enabled, bool trial, bool selected, int pid) =>
        pid>0 && !selected && (enabled || trial);

    internal static bool ValidThermalReading(double? temperature) => temperature is >0 and <=200;
    internal static long FreshGpuTick(long started,long now,double? nativeEdge,double? nativeHotspot,bool hotspotRequired)
    {
        // Never give an HWiNFO registry fallback a new timestamp. Its sampledAt value
        // means the value was read, not that the hardware supplied a fresh reading.
        if(started<=0 || now<started || now-started>2500 || !ValidThermalReading(nativeEdge) ||
            hotspotRequired && !ValidThermalReading(nativeHotspot))return 0;
        return started;
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            bool enabled;
            bool rtssMirror;
            bool autoRec, permitFallback;
            int delayMs;
            lock (_lock)
            {
                enabled = _cfg.Enabled;
                rtssMirror = _cfg.RtssMirror;
                autoRec = _cfg.AutoRecordGames;
                permitFallback=_cfg.PresentMonFallback && (enabled || autoRec);
                delayMs = Trial.Armed?200:enabled ? _cfg.PollMs : 1500;
                if (_sessPid>0 && autoRec) delayMs=Math.Min(delayMs,750);
            }

            try
            {
                var rtss = ReadRtssForeground();
                _lastRtssBufPos=rtss.bufPos;
                bool isRtssGame = rtss.ok && rtss.pid > 0 && IsGameExe(rtss.exeName);
                // A shared memory map can exist while the foreground game supplies no new frames.
                long tick=Environment.TickCount64;
                if(_rtssPid!=rtss.pid || rtss.newFrameTimesMs.Count>0)
                { _rtssPid=rtss.pid; _rtssLastSample=tick; }
                bool hasInterval=isRtssGame && rtss.liveFps>0;
                if(isRtssGame && (rtss.bufPos>=1024 || tick-_rtssLastSample>3200) && (permitFallback || Trial.Armed))
                    isRtssGame=false;
                int activePid = isRtssGame ? rtss.pid : 0;
                string activeExe = isRtssGame ? rtss.exeName : "";
                string activeApi = isRtssGame ? rtss.api : "";
                double activeLiveFps = isRtssGame ? rtss.liveFps : 0;
                double activeFrameMs = isRtssGame ? rtss.frameTimeMs : 0;
                double activeLow1 = isRtssGame ? rtss.low1 : 0;
                double activeLow01 = isRtssGame ? rtss.low01 : 0;
                List<double> activeNewFrames = isRtssGame ? rtss.newFrameTimesMs : new List<double>();
                bool usingPresentMon = false;
                List<double> gpuBusyBatch = new();

                if (!isRtssGame)
                {
                    var fg = DetectWin32ForegroundVaultGame();
                    if (fg.isGame && fg.pid > 0)
                    {
                        activePid = fg.pid;
                        activeExe = fg.exeName;
                        activeApi = "Win32/3D";
                        if (NeedsFallback(permitFallback,Trial.Armed,isRtssGame,activePid))
                        {
                            EnsurePresentMonSampler(activePid);
                            var pm = DrainPresentMonSample(activePid,gpuBusyBatch);
                            if (pm.hasSample)
                            {
                                usingPresentMon = true;
                                activeLiveFps = pm.liveFps;
                                activeFrameMs = pm.frameTimeMs;
                                activeLow1 = pm.low1Fps;
                                activeLow01 = pm.low01Fps;
                                activeNewFrames = pm.newFramesMs;
                                if (!string.IsNullOrEmpty(pm.api)) activeApi = pm.api;
                            }
                        }
                        else
                        {
                            StopPresentMonSampler();
                        }
                    }
                    else
                    {
                        StopPresentMonSampler();
                    }
                }
                else
                {
                    StopPresentMonSampler();
                }

                bool intervalOnly=!isRtssGame && !usingPresentMon && hasInterval && activePid==rtss.pid;
                if(intervalOnly)
                {
                    activeApi=rtss.api;
                    activeLiveFps=rtss.liveFps;
                    activeFrameMs=rtss.frameTimeMs;
                }
                // Drop the boundary poll on either side of an ETW/RTSS handoff.
                // Its time span may intersect frames already ingested from the other provider.
                if(activePid!=_lastMeasuredPid || usingPresentMon!=_fromPm)
                {
                    activeNewFrames.Clear();
                    gpuBusyBatch.Clear();
                }
                _lastMeasuredPid=activePid;
                _fromPm=usingPresentMon;
                bool isGame = activePid > 0 && IsGameExe(activeExe);
                if(isGame){_lastGameExe=activeExe;_lastGamePid=activePid;_backgroundCheck=0;}
                var measurement=Trial.Observe(isGame?activePid:0,isRtssGame?"RTSS":"PresentMon",
                    Environment.TickCount64,rtss.begin,rtss.end,rtss.dwFrames,activeNewFrames);
                bool shouldSampleHw = enabled || isGame || Environment.TickCount64 < Interlocked.Read(ref _panelDemandUntil);

                if (shouldSampleHw && (_lastHwReadTick==0 || Environment.TickCount64-_lastHwReadTick>=900))
                {
                    _lastHwReadTick=Environment.TickCount64;
                    RefreshHwCache();
                }
                if ((enabled || isGame) && (DateTime.UtcNow - _lastDisplayCheckUtc).TotalSeconds >= 5)
                {
                    try
                    {
                        var sc = Screen.PrimaryScreen;
                        _cachedDisplay = sc != null ? $"{sc.Bounds.Width}×{sc.Bounds.Height}" : "";
                        _cachedGpuProfile = _hwTv.GetCurrentGpuProfile();
                        var liveTuning = GpuTuningReadback.Read();
                        _cachedGpuTuningStatus = liveTuning == null ? "Preset "+_cachedGpuProfile+" (unverified)"
                            : liveTuning.IsFactory ? "Factory" : liveTuning.IsFactoryPowerAndClocks ? "Factory clocks · custom"
                            : $"Custom {liveTuning.MaxClockMHz} MHz {liveTuning.PowerPercent:+0;-0;0}%";
                    }
                    catch { }
                    _lastDisplayCheckUtc = DateTime.UtcNow;
                }

                var sysM = ReadWindowsSysMetrics();
                long nativeReadTick=Environment.TickCount64;
                var ng = _nativeGpu.Sample(isGame ? activeExe : "", enabled || isGame);
                if(Environment.TickCount64-_lastHwReadTick>2500)_hwCache=default;

                double? gpuTempEff = ValidThermalReading(ng.GpuEdgeTemp) ? ng.GpuEdgeTemp : ng.HasHybridIgpu ? null : _hwCache.gpuT;
                double? gpuHsEff = ValidThermalReading(ng.GpuHotSpotTemp) ? ng.GpuHotSpotTemp : ng.HasHybridIgpu ? null : _hwCache.gpuHs;
                bool singleBoard = !ng.HasHybridIgpu && _hwCache.ok;
                double? gpuMemEff = ng.GpuMemTemp ?? (singleBoard ? _hwCache.gpuMem : null);
                double? gpuPwrEff = ng.GpuPowerW ?? (singleBoard ? _hwCache.gpuPwr : null);
                double? gpuClkEff = ng.GpuCoreMhz ?? (singleBoard ? _hwCache.gpuClk : null);
                double? gpuUtilEff = ng.GpuUtilPct ?? (singleBoard ? _hwCache.gpuUtil : null);
                double? cpuUtilEff = _hwCache.ok && _hwCache.cpuUtil.HasValue ? _hwCache.cpuUtil : (sysM.cpuPct > 0 ? sysM.cpuPct : null);
                if (ThermalSampleObserved != null && ((gpuHsEff ?? 0) > 0 || (_hwCache.cpuT ?? 0) > 0))
                {
                    try { ThermalSampleObserved.Invoke(isGame ? activeExe : "Desktop", gpuHsEff ?? gpuTempEff ?? 0, _hwCache.cpuT ?? 0); } catch { }
                }

                // Track per-game session lifecycle
                if (isGame && autoRec)
                {
                    if (activePid != _sessPid || !activeExe.Equals(_sessExe, StringComparison.OrdinalIgnoreCase))
                    {
                        FlushSession();
                        _sessionGpuBusyMs.Clear();
                        activeNewFrames.Clear();
                        gpuBusyBatch.Clear();
                        _sessPid = activePid;
                        _sessExe = activeExe;
                        _sessApi = activeApi;
                        _sessStartUtc = DateTime.UtcNow;
                        _sessionFrames.Clear(); _busySum=0; _busyCount=0; _captureBackend="";
                        _floorMs=Math.Clamp(_cfg.StutterFloorMs,8,250);
                        _multiple=Math.Clamp(_cfg.StutterMultiplier,1.1,10);
                        _outputMode=_gameKey=_windowSize=_scheduling="";
                        _learningCapture=new();
                        _nextEvidenceTick=0;
                        _frameTimesMs.Clear();
                        _sparklineMs.Clear();
                        _peakFanRpm = _peakFanPct = _fanRpmAtPeakEdge = _fanPctAtPeakEdge = null;
                        _peakCpuT = _peakGpuT = _peakGpuHs = _peakGpuMem = _sumCpuPpt = _sumGpuPwr = _sumGpuUtil = _sumCpuUtil = 0;
                        _maxPptPct = _maxTdcPct = _maxEdcPct = _maxThermPct = 0;
                        _pptSamples = _gpuPwrSamples = _utilSamples = _cpuUtilSamples = _earlyStutters = _totalLiveStutters = 0;
                        _sessBgCulprits = new List<string>();
                        _lastBgSnapUtc = DateTime.MinValue;
                        _sessWheaStart = _hwCache.whea ?? 0;
                    }
                    else if (!string.IsNullOrEmpty(activeApi) && (_sessApi == "" || _sessApi == "Win32/3D"))
                    {
                        _sessApi = activeApi;
                    }

                    ReadOutputEvidence(activePid);
                    _busySum+=gpuBusyBatch.Sum();
                    _busyCount+=gpuBusyBatch.Count;
                    _sessionGpuBusyMs.AddRange(gpuBusyBatch);
                    if(_sessionGpuBusyMs.Count>20000)_sessionGpuBusyMs.RemoveRange(0,_sessionGpuBusyMs.Count-18000);
                    double elapsedSessSec = (DateTime.UtcNow - _sessStartUtc).TotalSeconds;
                    double curAvgMs = _frameTimesMs.Count > 10 ? _frameTimesMs.TakeLast(120).Average() : 16.6;
                    double curSpikeThresh = Math.Max(_floorMs, curAvgMs * _multiple);

                    // Pull new frame times from RTSS ring buffer or PresentMon fallback stream
                    if(activeNewFrames.Count>0)
                    {
                        var backend=usingPresentMon?"PresentMon":"RTSS";
                        _captureBackend=_captureBackend.Length==0 || _captureBackend==backend?backend:"RTSS + PresentMon";
                    }
                    if (activeNewFrames.Count > 0)
                    {
                        foreach (var ft in activeNewFrames)
                        {
                            if (ft > 0.3 && ft < 2000)
                            {
                                _sessionFrames.Add(ft);
                                _frameTimesMs.Enqueue(ft);
                                if (ft > curSpikeThresh) { _totalLiveStutters++; if (elapsedSessSec <= 60.0) _earlyStutters++; }
                                if (_frameTimesMs.Count > 18000) _frameTimesMs.Dequeue();
                                _sparklineMs.Enqueue(ft);
                                while (_sparklineMs.Count > 120) _sparklineMs.Dequeue();
                            }
                        }
                    }

                    // Always record GPU thermals/power/utilization & CPU utilization from merged Native ADL2/NVML + HWiNFO64 SM2
                    double? rpm = ng.GpuFanRpm is >=0 and <20000 ? ng.GpuFanRpm : null;
                    double? duty = ng.GpuFanPct is >=0 and <=100 ? ng.GpuFanPct : null;
                    if (rpm.HasValue) _peakFanRpm = Math.Max(_peakFanRpm ?? 0,rpm.Value);
                    if (duty.HasValue) _peakFanPct = Math.Max(_peakFanPct ?? 0,duty.Value);
                    if (gpuTempEff>0 && gpuTempEff>=_peakGpuT)
                    {
                        _fanRpmAtPeakEdge = rpm;
                        _fanPctAtPeakEdge = duty;
                    }
                    _peakGpuT = Math.Max(_peakGpuT, gpuTempEff ?? 0);
                    _peakGpuHs = Math.Max(_peakGpuHs, gpuHsEff ?? 0);
                    _peakGpuMem = Math.Max(_peakGpuMem, gpuMemEff ?? 0);
                    if (gpuPwrEff.HasValue && gpuPwrEff.Value > 0) { _sumGpuPwr += gpuPwrEff.Value; _gpuPwrSamples++; }
                    if (gpuUtilEff.HasValue) { _sumGpuUtil += gpuUtilEff.Value; _utilSamples++; }
                    if (cpuUtilEff.HasValue) { _sumCpuUtil += cpuUtilEff.Value; _cpuUtilSamples++; }

                    if (_hwCache.ok)
                    {
                        _peakCpuT = Math.Max(_peakCpuT, _hwCache.cpuT ?? 0);
                        if (_hwCache.ppt.HasValue && _hwCache.ppt.Value > 0) { _sumCpuPpt += _hwCache.ppt.Value; _pptSamples++; }
                        _maxPptPct = Math.Max(_maxPptPct, _hwCache.pptPct ?? 0);
                        _maxTdcPct = Math.Max(_maxTdcPct, _hwCache.tdcPct ?? 0);
                        _maxEdcPct = Math.Max(_maxEdcPct, _hwCache.edcPct ?? 0);
                        _maxThermPct = Math.Max(_maxThermPct, _hwCache.thermPct ?? 0);
                    }
                    if ((DateTime.UtcNow - _lastBgSnapUtc).TotalSeconds >= 25)
                    {
                        _sessBgCulprits = CaptureTopBgCulprits(_sessPid);
                        _lastBgSnapUtc = DateTime.UtcNow;
                    }
                }
                else if (_sessPid != 0)
                {
                    FlushSession();
                }

                double dur = _sessStartUtc > DateTime.MinValue ? (DateTime.UtcNow - _sessStartUtc).TotalSeconds : 0;
                var m = _sessionFrames.Read(_floorMs,_multiple);
                double liveFps = isGame && activeLiveFps > 0 ? Math.Round(activeLiveFps, 0) : 0;
                double liveFrameMs = isGame && activeFrameMs > 0 && activeFrameMs < 2000 ? Math.Round(activeFrameMs, 1) : 0;

                // Evaluate real-time in-game safety & stutter alerts (quiet HUD banner + optional soft beep, 30s cooldown)
                if (_cfg.Enabled && _cfg.EnableAlerts)
                {
                    void FireAlert(string key, string level, string msg)
                    {
                        if (_alertCooldowns.TryGetValue(key, out var next) && DateTime.UtcNow < next) return;
                        _alertCooldowns[key] = DateTime.UtcNow.AddSeconds(30);
                        _activeAlert = msg;
                        _activeAlertLevel = level;
                        _alertUntilUtc = DateTime.UtcNow.AddSeconds(10);
                        if (_cfg.AlertSound && !_headless)
                        {
                            try { System.Media.SystemSounds.Exclamation.Play(); } catch { }
                        }
                        _runner.Log("Overlay Alert", $"[{level.ToUpperInvariant()}] {msg}");
                    }

                    if ((_hwCache.whea ?? 0) > 0)
                        FireAlert("whea", "critical", $"WHEA ERROR ({_hwCache.whea}) — check CPU/RAM/GPU OC");
                    else if ((gpuHsEff ?? 0) >= _cfg.HotspotWarningC)
                        FireAlert("gpu_hs", "warn", $"GPU Hot Spot {gpuHsEff:0}C - pause and check cooling");
                    else if ((_hwCache.cpuT ?? 0) >= _cfg.CpuWarningC)
                        FireAlert("cpu_t", "warn", $"CPU {_hwCache.cpuT:0}°C — check AIO pump / PBO limits");
                    else if (isGame && _sparklineMs.Count >= 60)
                    {
                        double avgSp = _sparklineMs.Average();
                        double thSp = Math.Max(_cfg.StutterFloorMs, avgSp * _cfg.StutterMultiplier);
                        int recentSpikes = _sparklineMs.Count(v => v > thSp);
                        if (recentSpikes >= _cfg.StutterCountWarning)
                            FireAlert("stutter", "warn", $"Stutter storm ({recentSpikes} spikes) — check background apps / cap");
                    }
                }
                if (!_cfg.EnableAlerts || !_cfg.Enabled || DateTime.UtcNow > _alertUntilUtc) { _activeAlert = ""; _activeAlertLevel = ""; }

                string background=!isGame && (enabled||autoRec)?BackgroundGame(ng.TopVramStealers,ng.TopRamStealers,tick):"";
                var snap = new OverlayLiveSnapshot
                {
                    Visible = enabled,
                    Mode = _cfg.Mode,
                    Corner = _cfg.Corner,
                    RtssConnected = rtss.ok,
                    RtssMirrored = false,
                    HwInfoConnected = _hwCache.ok,
                    HwInfoSource = _hwSourceCache,
                    HwInfoSm2Expired = _hwSm2ExpiredCache,
                    IsGameActive = isGame,
                    ActiveApp = isGame ? PrettyGameName(activeExe) : "Desktop",
                    BackgroundGame = background,
                    ActiveProcessId = isGame ? activePid : 0,
                    ActiveExe = isGame ? activeExe : "",
                    ActiveApi = isGame ? activeApi : "",
                    GpuProfile = _cachedGpuProfile,
                    GpuTuningStatus = _cachedGpuTuningStatus,
                    DisplayLabel = _cachedDisplay,
                    Reading = measurement,
                    FrameSource = measurement.Source??"",
                    HwInfoReadAtTick = _hwCache.ok || _hwSourceCache=="registry_vsb_gadget" ? _lastHwReadTick : 0,
                    NativeReadTick = nativeReadTick,
                    NativeReading = ng,
                    SampledAtTick = FreshGpuTick(nativeReadTick, Environment.TickCount64, ng.GpuEdgeTemp,
                        ng.GpuHotSpotTemp, ng.AdlConnected || gpuHsEff.HasValue),
                    MeasurementTick = measurement.At,
                    MeasuredFps = measurement.Fps,
                    SessionFrames = _sessionFrames.Count,
                    MeasuredSeconds=Math.Round(_sessionFrames.Seconds,1),
                    CaptureState=!isGame?(background.Length>0?"Background game · FPS paused":"Idle"):!autoRec?"Recording off":activeNewFrames.Count>0?
                        (usingPresentMon?"PresentMon":"RTSS"):intervalOnly?"RTSS live FPS only":!isRtssGame && !permitFallback?"Fallback off":
                        DateTime.UtcNow<_presentMonBackoffUntilUtc?"PresentMon unavailable":"Waiting for frame data",
                    SessionSec = Math.Round(dur, 0),
                    LiveFps = liveFps,
                    AvgFps = m.avgFps,
                    Low1Fps = m.low1Fps > 0 ? m.low1Fps : (isGame && activeLow1 > 0 ? Math.Round(activeLow1, 1) : 0),
                    Low01Fps = m.low01Fps > 0 ? m.low01Fps : (isGame && activeLow01 > 0 ? Math.Round(activeLow01, 1) : 0),
                    MinFps = m.minFps,
                    MaxFps = m.maxFps,
                    FrameMs = liveFrameMs,
                    AvgFrameMs = m.avgMs,
                    P99Ms = m.p99Ms,
                    Stutters = m.stutters,
                    StuttersPerMin = m.stuttersPerMin,
                    SparklineMs = _sparklineMs.ToArray(),
                    CpuTemp = _hwCache.cpuT,
                    CpuVrmTemp = _hwCache.vrmT,
                    CpuPpt = _hwCache.ppt,
                    CpuPptCap = _hwCache.pptCap,
                    CpuTdc = _hwCache.tdc,
                    CpuEdc = _hwCache.edc,
                    CpuVcore = _hwCache.vcore,
                    CpuFan1 = _hwCache.fan1,
                    CpuPump = _hwCache.pump,
                    Rail12V = _hwCache.r12,
                    GpuTemp = gpuTempEff,
                    GpuHotSpot = gpuHsEff,
                    GpuMemTemp = gpuMemEff,
                    GpuPower = gpuPwrEff,
                    GpuPowerSource = !gpuPwrEff.HasValue ? "" : !ng.GpuPowerW.HasValue && singleBoard
                        ? "HWiNFO TGP" : ng.AdlConnected ? "AMD ASIC" : ng.NvmlConnected ? "NVIDIA NVML" : "",
                    GpuClock = gpuClkEff,
                    GpuUtil = gpuUtilEff,
                    CpuUtil = _hwCache.cpuUtil,
                    PptLimitPct = _hwCache.pptPct,
                    TdcLimitPct = _hwCache.tdcPct,
                    EdcLimitPct = _hwCache.edcPct,
                    ThermalLimitPct = _hwCache.thermPct,
                    RamTemp = _hwCache.ramT,
                    WheaErrors = _hwCache.whea,
                    AdlConnected = ng.AdlConnected,
                    NvmlConnected = ng.NvmlConnected,
                    GpuVendor = ng.GpuVendor,
                    PrimaryGpuName = ng.PrimaryGpuName,
                    TelemetryBackend = usingPresentMon ? $"{ng.TelemetryBackend} + PresentMon ETW" : ng.TelemetryBackend,
                    GpuMemClockMhz = ng.GpuMemMhz,
                    GpuVoltageMv = ng.GpuVoltageMv,
                    GpuFanRpm = ng.GpuFanRpm,
                    GpuFanPct = ng.GpuFanPct,
                    PcieGen = ng.PcieGen,
                    PcieLanes = ng.PcieLanes,
                    VramUsedGb = ng.VramUsedGb ?? 0,
                    VramTotalGb = ng.VramUsedGb.HasValue ? ng.VramTotalGb : 0,
                    VramSharedMb = ng.VramSharedMb,
                    HasHybridIgpu = ng.HasHybridIgpu,
                    IgpuName = ng.IgpuName,
                    IgpuUsedMb = ng.IgpuUsedMb,
                    IgpuOffloadedCount = ng.IgpuOffloadedCount,
                    TopVramStealers = ng.TopVramStealers,
                    TopRamStealers = ng.TopRamStealers,
                    SysCpuPct = sysM.cpuPct,
                    SysRamUsedGb = sysM.ramUsedGb,
                    SysRamTotalGb = sysM.ramTotalGb,
                    SysRamPct = sysM.ramPct,
                    ActiveAlert = _activeAlert,
                    ActiveAlertLevel = _activeAlertLevel,
                    SampledAt = DateTime.Now.ToString("HH:mm:ss")
                };

                if (isGame)
                {
                    var image=TryQueryProcessImagePathFast(activePid);
                    if (!string.IsNullOrEmpty(image) && Path.GetFileName(image).Equals(activeExe,StringComparison.OrdinalIgnoreCase))
                    {
                        snap.HudGameKey=CinemaAndSystemService.AvKey("game",image);
                        snap.HudGameName=snap.ActiveApp;
                    }
                }
                else
                {
                    snap.HudGameKey=_latest.HudGameKey;
                    snap.HudGameName=_latest.HudGameName;
                }
                if (!_headless)
                {
                    // A shared mapping alone does not establish that the game is rendering via RTSS.
                    snap.RtssMirrored=enabled && rtssMirror && isGame && isRtssGame
                        && rtss.bufPos<1024 && tick-_rtssLastSample<=3200 && WriteRtssOsdSlot(snap);
                    if (!snap.RtssMirrored && _rtssOwnsSlot) ClearRtssOsdSlot();
                }
                lock (_lock) _latest = snap;
            }
            catch { }

            try { await Task.Delay(delayMs, ct); } catch { break; }
        }

        FlushSession();
        StopPresentMonSampler();
        ClearRtssOsdSlot(shutdown: true);
    }

    private void FlushSession()
    {
        _liveLearningDisplay=null;
        if (_sessPid == 0 || string.IsNullOrWhiteSpace(_sessExe)) return;
        double dur = (DateTime.UtcNow - _sessStartUtc).TotalSeconds;
        if (dur >= 15.0 && _sessionFrames.Count >= 90 && _sessionFrames.Seconds >= 2)
        {
            var m = _sessionFrames.Read(_floorMs,_multiple);
            var busySnap = _sessionGpuBusyMs.ToList();
            double avgGpuBusy = _busyCount>0?Math.Round(_busySum/_busyCount,2):0;
            double avgGpuPwr = _gpuPwrSamples > 0 ? Math.Round(_sumGpuPwr / _gpuPwrSamples, 1) : 0;
            var sess = new GamePerfSession
            {
                Date = _sessStartUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
                Source = "live",
                Api = _sessApi,
                DurationSec = Math.Round(dur, 1),
                Frames = _sessionFrames.Count,
                GameKey=_gameKey,WindowSize=_windowSize,Scheduling=_scheduling,
                SampleSeconds=Math.Round(_sessionFrames.Seconds,2), CaptureBackend=_captureBackend, OutputMode=_outputMode,
                FrameScope="All valid captured frames including loads. Timeline shows up to the last 18000 frames.",
                StutterThresholdMs=m.threshold,
                AvgFps = m.avgFps, Low1Fps = m.low1Fps, Low01Fps = m.low01Fps,
                MinFps = m.minFps, MaxFps = m.maxFps, AvgFrameMs = m.avgMs,
                P50Ms = m.p50, P90Ms = m.p90, P95Ms = m.p95, P99Ms = m.p99Ms, P999Ms = m.p999,
                StutterEvents=_sessionFrames.Events(_floorMs,_multiple),
                AvgGpuBusyMs = avgGpuBusy,
                AvgCpuWaitMs = avgGpuBusy > 0 ? Math.Round(Math.Max(0, m.avgMs - avgGpuBusy), 2) : 0,
                FpsPerWatt = avgGpuPwr > 10 ? Math.Round(m.avgFps / avgGpuPwr, 3) : 0,
                Stutters = m.stutters, StuttersPerMin = m.stuttersPerMin,
                PeakCpuTemp = Math.Round(_peakCpuT, 1),
                PeakFanRpm = _peakFanRpm, PeakFanPct = _peakFanPct,
                FanRpmAtPeakEdge = _fanRpmAtPeakEdge, FanPctAtPeakEdge = _fanPctAtPeakEdge,
                PeakGpuTemp = Math.Round(_peakGpuT, 1),
                PeakGpuHotSpot = Math.Round(_peakGpuHs, 1),
                PeakGpuMemTemp = Math.Round(_peakGpuMem, 1),
                AvgCpuPpt = _pptSamples > 0 ? Math.Round(_sumCpuPpt / _pptSamples, 1) : 0,
                AvgGpuPower = avgGpuPwr,
                AvgGpuUtil = _utilSamples > 0 ? Math.Round(_sumGpuUtil / _utilSamples, 1) : 0,
                AvgCpuUtil = _cpuUtilSamples > 0 ? Math.Round(_sumCpuUtil / _cpuUtilSamples, 1) : 0,
                MaxPptLimitPct = Math.Round(_maxPptPct, 0),
                MaxTdcLimitPct = Math.Round(_maxTdcPct, 0),
                MaxEdcLimitPct = Math.Round(_maxEdcPct, 0),
                MaxThermalLimitPct = Math.Round(_maxThermPct, 0),
                EarlySpikePct = _totalLiveStutters > 0 ? Math.Round(100.0 * _earlyStutters / _totalLiveStutters, 0) : 0,
                WarmupTrimmed = false,
                FrameTimelineMs = DownsampleTimeline(_frameTimesMs.ToList(), 120),
                GpuBusyTimelineMs = DownsampleTimeline(busySnap, 120),
                TopBgProcesses = _sessBgCulprits.ToList(),
                WheaDelta = Math.Max(0, (_hwCache.whea ?? 0) - _sessWheaStart)
            };
            sess.Bottleneck = ClassifyBottleneck(sess.AvgFps, sess.Low1Fps, sess.AvgGpuUtil, sess.PeakCpuTemp, sess.PeakGpuHotSpot, sess.PeakGpuMemTemp, sess.MaxThermalLimitPct, sess.MaxPptLimitPct, sess.MaxTdcLimitPct);
            StampActiveRigAndGameConfig(sess, _sessExe);
            StampLearning(sess);
            string savedExe = _sessExe;
            lock (_lock)
            {
                if (!_stats.TryGetValue(savedExe, out var rec))
                {
                    rec = new GamePerfRecord { ExeName = savedExe, GameName = PrettyGameName(savedExe), Api = _sessApi };
                    _stats[savedExe] = rec;
                }
                MergeSession(rec, sess, _cfg.HotspotWarningC);
            }
            SaveStats();
            try { OnSessionSaved?.Invoke(savedExe, sess); } catch { }
        }
        _sessPid = 0;
        _sessExe = "";
        _sessApi = "";
        _sessionFrames.Clear();
        _sparklineMs.Clear();
        _frameTimesMs.Clear();
    }

    private static List<string> CaptureTopBgCulprits(int gamePid)
    {
        try
        {
            var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "Idle", "System", "Registry", "dwm", "csrss", "smss", "wininit", "services", "lsass",
                "svchost", "explorer", "SearchHost", "StartMenuExperienceHost", "ultimatecontrolcenter",
                "msedgewebview2", "rtss", "hwinfo64", "Memory Compression", "MsMpEng", "WmiPrvSE"
            };
            var allProcs = Process.GetProcesses();
            try
            {
                return allProcs
                    .Where(p => { try { return p.Id != gamePid && !skip.Contains(p.ProcessName) && p.WorkingSet64 > 150L * 1024 * 1024; } catch { return false; } })
                    .GroupBy(p => p.ProcessName, StringComparer.OrdinalIgnoreCase)
                    .Select(g => (Name: g.Key, Mb: Math.Round(g.Sum(p => { try { return p.WorkingSet64; } catch { return 0L; } }) / (1024.0 * 1024.0))))
                    .OrderByDescending(x => x.Mb)
                    .Take(5)
                    .Select(x => $"{x.Name} ({x.Mb:0} MB)")
                    .ToList();
            }
            finally
            {
                foreach (var p in allProcs) { try { p.Dispose(); } catch { } }
            }
        }
        catch { return new List<string>(); }
    }

    private void RefreshHwCache()
    {
        try
        {
            var raw = _perf.ReadHwInfoSharedMemory();
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(raw));
            var root = doc.RootElement;
            _hwSourceCache = root.TryGetProperty("source", out var srcEl) ? (srcEl.GetString() ?? "") : "";
            _hwSm2ExpiredCache = root.TryGetProperty("sm2ExpiredOrDisabledWhileRunning", out var expEl) && expEl.ValueKind == JsonValueKind.True;
            bool ok = root.TryGetProperty("available", out var av) && av.GetBoolean();
            // Registry gadget values can outlive the sensor process. They remain visible
            // in diagnostics, but never override live hardware or feed thermal decisions.
            if (!ok || _hwSourceCache != "sm2_shared_memory" || _hwSm2ExpiredCache)
            {
                _hwCache = default;
                return;
            }

            double? FindH(string title)
            {
                if (!root.TryGetProperty("highlights", out var hs) || hs.ValueKind != JsonValueKind.Array) return null;
                foreach (var h in hs.EnumerateArray())
                    if (h.TryGetProperty("title", out var t) && string.Equals(t.GetString(), title, StringComparison.OrdinalIgnoreCase))
                        if (h.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.Number) return v.GetDouble();
                return null;
            }
            double? FindR(string[] groupSub, string unit, string[] labelPats)
            {
                if (!root.TryGetProperty("readings", out var rs) || rs.ValueKind != JsonValueKind.Array) return null;
                foreach (var r in rs.EnumerateArray())
                {
                    string g = r.TryGetProperty("group", out var ge) ? (ge.GetString() ?? "") : "";
                    if (groupSub.Length > 0 && !groupSub.Any(gs => g.Contains(gs, StringComparison.OrdinalIgnoreCase))) continue;
                    string u = r.TryGetProperty("unit", out var ue) ? (ue.GetString() ?? "") : "";
                    if (!string.Equals(u, unit, StringComparison.OrdinalIgnoreCase)) continue;
                    string l = r.TryGetProperty("label", out var le) ? (le.GetString() ?? "") : "";
                    if (labelPats.Any(lp => l.Contains(lp, StringComparison.OrdinalIgnoreCase)))
                        if (r.TryGetProperty("value", out var ve) && ve.ValueKind == JsonValueKind.Number) return ve.GetDouble();
                }
                return null;
            }
            double? pptCap = null;
            if (root.TryGetProperty("impliedLimits", out var imp) && imp.ValueKind == JsonValueKind.Object && imp.TryGetProperty("pptW", out var pw) && pw.ValueKind == JsonValueKind.Number)
                pptCap = pw.GetDouble();

            var wheaD = FindH("WHEA Errors");
            _hwCache = (
                FindH("CPU Temp (Tctl/Tdie)"), FindH("CPU VRM Temp"), FindH("CPU PPT"), pptCap,
                FindH("CPU TDC"), FindH("CPU EDC"), FindH("CPU Vcore (SVI3)"),
                FindH("CPU Fan 1 / Cooler"), FindH("CPU Fan 2 / Pump"), FindH("+12V Rail"),
                FindH("GPU Edge Temp"), FindH("GPU Hot Spot"), FindH("GPU Mem Junction"),
                FindH("GPU Power (TGP)"), FindH("GPU Clock"),
                FindR(new[] { "dGPU", "6950", "Radeon", "NVIDIA", "GeForce" }, "%", new[] { "GPU Utilization", "GPU-Auslastung", "GPU Core Load", "GPU D3D" }),
                FindR(new[] { "CPU" }, "%", new[] { "Total CPU Usage", "CPU-Gesamtauslastung", "Total CPU Utility" }),
                FindR(new[] { "CPU" }, "%", new[] { "CPU PPT Limit" }),
                FindR(new[] { "CPU" }, "%", new[] { "CPU TDC-Grenzwert", "CPU TDC Limit" }),
                FindR(new[] { "CPU" }, "%", new[] { "CPU EDC-Grenzwert", "CPU EDC Limit" }),
                FindR(new[] { "CPU" }, "%", new[] { "Thermischer Grenzwert", "Thermal Limit" }),
                FindH("DDR5 DIMM Temp"),
                wheaD.HasValue ? (int)Math.Round(wheaD.Value) : null, true
            );
        }
        catch { _hwCache = default; _hwSourceCache=""; _hwSm2ExpiredCache=false; }
    }

    private (bool ok, int pid, string exeName, string api, double liveFps, double frameTimeMs, double low1, double low01, uint dwFrames, uint bufPos, uint begin, uint end, List<double> newFrameTimesMs) ReadRtssForeground()
    {
        var list = new List<double>();
        IntPtr hMap = OpenFileMappingW(FILE_MAP_READ, false, "RTSSSharedMemoryV2");
        if (hMap == IntPtr.Zero) return (false, 0, "", "", 0, 0, 0, 0, 0, 0, 0, 0, list);
        IntPtr p = IntPtr.Zero;
        try
        {
            p = MapViewOfFile(hMap, FILE_MAP_READ, 0, 0, UIntPtr.Zero);
            if (p == IntPtr.Zero) return (false, 0, "", "", 0, 0, 0, 0, 0, 0, 0, 0, list);
            uint sig = (uint)Marshal.ReadInt32(p, 0);
            if (sig != RTSS_SIG) return (false, 0, "", "", 0, 0, 0, 0, 0, 0, 0, 0, list);

            int appEntrySz = Marshal.ReadInt32(p, 8);
            int appArrOff = Marshal.ReadInt32(p, 12);
            int appArrLen = Marshal.ReadInt32(p, 16);
            if(appEntrySz<5024 || appArrOff<=0 || appArrLen is <=0 or >4096)
                return (true,0,"","",0,0,0,0,0,0,0,0,list);
            int fgIdx = Marshal.ReadInt32(p, 64);
            GetWindowThreadProcessId(GetForegroundWindow(),out uint foregroundPid);
            uint nowTick = unchecked((uint)Environment.TickCount);

            bool IsActiveGameSlot(int o, out uint slotAgeMs)
            {
                slotAgeMs = uint.MaxValue;
                int pid0 = Marshal.ReadInt32(p, o);
                if (pid0 <= 0 || pid0!=foregroundPid) return false;
                uint f0 = (uint)Marshal.ReadInt32(p, o + 264);
                if ((f0 & 0xFFFF) == 0) return false;
                uint ft0 = (uint)Marshal.ReadInt32(p, o + 280);
                if (ft0 == 0) return false;
                uint t10 = (uint)Marshal.ReadInt32(p, o + 272);
                uint rawAge = unchecked(nowTick - t10);
                // Allow slight skew between timeGetTime() and GetTickCount()
                uint age = rawAge > 0xFFFF0000u ? 0u : rawAge;
                if (age > 2500u) return false;

                byte[] nb = new byte[260];
                Marshal.Copy(IntPtr.Add(p, o + 4), nb, 0, 260);
                int z0 = Array.IndexOf(nb, (byte)0);
                string full0 = Encoding.Default.GetString(nb, 0, z0 >= 0 ? z0 : nb.Length).Trim();
                string exe0 = string.IsNullOrEmpty(full0) ? "" : Path.GetFileName(full0);
                if (!IsGameExe(exe0)) return false;

                slotAgeMs = age;
                return true;
            }

            int chosenOff = -1;
            if (fgIdx >= 0 && fgIdx < appArrLen)
            {
                int o = appArrOff + fgIdx * appEntrySz;
                if (IsActiveGameSlot(o, out _)) chosenOff = o;
            }
            if (chosenOff < 0)
            {
                uint bestAge = uint.MaxValue;
                for (int i = 0; i < Math.Min(appArrLen, 256); i++)
                {
                    int o = appArrOff + i * appEntrySz;
                    if (IsActiveGameSlot(o, out uint age) && age < bestAge)
                    {
                        bestAge = age;
                        chosenOff = o;
                    }
                }
            }
            if (chosenOff < 0) return (true, 0, "", "", 0, 0, 0, 0, 0, 0, 0, 0, list);

            int pid = Marshal.ReadInt32(p, chosenOff);
            byte[] nameBytes = new byte[260];
            Marshal.Copy(IntPtr.Add(p, chosenOff + 4), nameBytes, 0, 260);
            int z = Array.IndexOf(nameBytes, (byte)0);
            string fullExe = Encoding.Default.GetString(nameBytes, 0, z >= 0 ? z : nameBytes.Length).Trim();
            string exeName = string.IsNullOrEmpty(fullExe) ? "" : Path.GetFileName(fullExe);
            uint flags = (uint)Marshal.ReadInt32(p, chosenOff + 264);
            uint t0 = (uint)Marshal.ReadInt32(p, chosenOff + 268);
            uint t1 = (uint)Marshal.ReadInt32(p, chosenOff + 272);
            uint frames = (uint)Marshal.ReadInt32(p, chosenOff + 276);
            uint ftUs = (uint)Marshal.ReadInt32(p, chosenOff + 280);
            double ftMs = ftUs > 0 ? ftUs / 1000.0 : 0;
            double fps = (t1 > t0 && frames > 0) ? (1000.0 * frames / (t1 - t0)) : (ftUs > 0 ? 1000000.0 / ftUs : 0);

            uint bufPos = (uint)Marshal.ReadInt32(p, chosenOff + 5020);
            double low1 = 0, low01 = 0;
            if (appEntrySz >= 9184)
            {
                low1 = (uint)Marshal.ReadInt32(p, chosenOff + 9176);
                low01 = (uint)Marshal.ReadInt32(p, chosenOff + 9180);
            }

            if (pid == _rtssPid && bufPos != _lastRtssBufPos && bufPos < 1024 && _lastRtssBufPos < 1024)
            {
                int delta = (int)((bufPos - _lastRtssBufPos + 1024) % 1024);
                for (int k = delta; k >= 1; k--)
                {
                    int idx = (int)((bufPos - k + 1024) % 1024);
                    uint sampleUs = (uint)Marshal.ReadInt32(p, chosenOff + 924 + idx * 4);
                    if (sampleUs > 300 && sampleUs < 2_000_000) list.Add(sampleUs / 1000.0);
                }
            }
            if(Marshal.ReadInt32(p,chosenOff)!=pid || (uint)Marshal.ReadInt32(p,chosenOff+272)!=t1)
                return (true,0,"","",0,0,0,0,0,0,0,0,[]);
            return (true, pid, exeName, DecodeApi(flags), fps, ftMs, low1, low01, frames, bufPos, t0, t1, list);
        }
        catch { return (false, 0, "", "", 0, 0, 0, 0, 0, 0, 0, 0, list); }
        finally
        {
            if (p != IntPtr.Zero) UnmapViewOfFile(p);
            CloseHandle(hMap);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryRegion
    {
        public IntPtr Base,Allocation;
        public uint Protection;
        public nuint RegionSize;
        public uint State,Access,Type;
    }
    [DllImport("kernel32.dll")]
    private static extern nuint VirtualQuery(IntPtr address,out MemoryRegion region,nuint size);
    internal static bool ValidOsdBounds(int offset,int size,int entries,ulong available) =>
        offset>=40 && size>=512 && entries is >1 and <=4096 && offset+(long)size*entries<=int.MaxValue &&
        (ulong)(offset+(long)size*entries)<=available;
    private static bool ValidOsdMap(IntPtr p,int offset,int size,int entries) =>
        VirtualQuery(p,out var region,(nuint)Marshal.SizeOf<MemoryRegion>())!=0 &&
        ValidOsdBounds(offset,size,entries,region.RegionSize);
    private readonly Lock _hudSlotLock=new();
    private bool WriteRtssOsdSlot(OverlayLiveSnapshot s)
    {
        lock (_hudSlotLock) return WriteRtssOsdSlotLocked(s);
    }
    private bool WriteRtssOsdSlotLocked(OverlayLiveSnapshot s)
    {
        IntPtr hMap = OpenFileMappingW(FILE_MAP_ALL_ACCESS, false, "RTSSSharedMemoryV2");
        if (hMap == IntPtr.Zero) return false;
        IntPtr p = IntPtr.Zero;
        try
        {
            p = MapViewOfFile(hMap, FILE_MAP_ALL_ACCESS, 0, 0, UIntPtr.Zero);
            if (p == IntPtr.Zero) return false;
            if ((uint)Marshal.ReadInt32(p, 0) != RTSS_SIG) return false;

            int osdSz = Marshal.ReadInt32(p, 20);
            int osdOff = Marshal.ReadInt32(p, 24);
            int osdLen = Marshal.ReadInt32(p, 28);
            if (!ValidOsdMap(p,osdOff,osdSz,osdLen)) return false;

            // Find our own slot or an empty slot (never hijack Afterburner/HWiNFO slots!)
            int slotOff = -1;
            for (int i = 1; i < osdLen; i++)
            {
                int o = osdOff + i * osdSz;
                string owner = ReadAnsi(p, o + 256, 256);
                if (owner == OSD_OWNER) { slotOff = o; break; }
                if (slotOff < 0 && string.IsNullOrEmpty(owner)) slotOff = o;
            }
            if (slotOff < 0) return false;

            GameOverlayConfig cfg;
            lock (_lock) cfg = _cfg;
            if (!cfg.Enabled || !cfg.RtssMirror) return false;
            string txt=OverlayHud.Mirror(s,cfg);
            if (txt.Length==0 || Marshal.ReadInt32(p,36)!=0) return false;
            GetWindowThreadProcessId(GetForegroundWindow(),out var current);
            if (current!=s.ActiveProcessId) return false;

            Marshal.WriteInt32(p, 36, 1); // dwBusy = 1
            try
            {
                string previous=ReadAnsi(p,slotOff+256,256);
                if (previous!="" && previous!=OSD_OWNER) return false;
                WriteAnsi(p, slotOff + 256, 256, OSD_OWNER);
                WriteAnsi(p,slotOff,256,OverlayHud.ShortMirror(txt));
                if (osdSz >= 4608) WriteAnsi(p, slotOff + 512, 4096, txt);
                int frame = Marshal.ReadInt32(p, 32);
                Marshal.WriteInt32(p, 32, frame + 1);
                _rtssOwnsSlot = true;
                return true;
            }
            finally { Marshal.WriteInt32(p, 36, 0); }
        }
        catch { return false; }
        finally
        {
            if (p != IntPtr.Zero) UnmapViewOfFile(p);
            CloseHandle(hMap);
        }
    }

    private void ClearRtssOsdSlot(bool shutdown = false)
    {
        lock (_hudSlotLock) ClearRtssOsdSlotLocked(shutdown);
    }

    // A normal poll can leave cleanup to the next tick. Shutdown has no next tick.
    internal static bool WaitForRtssSlot(Func<bool> isFree, bool shutdown) =>
        shutdown ? SpinWait.SpinUntil(isFree, 75) : isFree();

    private void ClearRtssOsdSlotLocked(bool shutdown)
    {
        if (!_rtssOwnsSlot) return;
        IntPtr hMap = OpenFileMappingW(FILE_MAP_ALL_ACCESS, false, "RTSSSharedMemoryV2");
        if (hMap == IntPtr.Zero) { _rtssOwnsSlot = false; return; }
        IntPtr p = IntPtr.Zero;
        try
        {
            p = MapViewOfFile(hMap, FILE_MAP_ALL_ACCESS, 0, 0, UIntPtr.Zero);
            if (p == IntPtr.Zero || (uint)Marshal.ReadInt32(p, 0) != RTSS_SIG) return;
            int osdSz = Marshal.ReadInt32(p, 20);
            int osdOff = Marshal.ReadInt32(p, 24);
            int osdLen = Marshal.ReadInt32(p, 28);
            if (!ValidOsdMap(p,osdOff,osdSz,osdLen)) return;
            if (!WaitForRtssSlot(() => Marshal.ReadInt32(p, 36) == 0, shutdown)) return;
            Marshal.WriteInt32(p, 36, 1);
            try
            {
                for (int i = 1; i < osdLen; i++)
                {
                    int o = osdOff + i * osdSz;
                    if (ReadAnsi(p, o + 256, 256) == OSD_OWNER)
                    {
                        WriteAnsi(p, o, 256, "");
                        WriteAnsi(p, o + 256, 256, "");
                        if (osdSz >= 4608) WriteAnsi(p, o + 512, 4096, "");
                    }
                }
                Marshal.WriteInt32(p, 32, Marshal.ReadInt32(p, 32) + 1);
                _rtssOwnsSlot = false; // Retry on the next poll if RTSS was busy.
            }
            finally { Marshal.WriteInt32(p, 36, 0); }
        }
        catch { }
        finally
        {
            if (p != IntPtr.Zero) UnmapViewOfFile(p);
            CloseHandle(hMap);
        }
    }

    private static string ReadAnsi(IntPtr basePtr, int off, int max)
    {
        byte[] b = new byte[max];
        Marshal.Copy(IntPtr.Add(basePtr, off), b, 0, max);
        int z = Array.IndexOf(b, (byte)0);
        return Encoding.ASCII.GetString(b, 0, z >= 0 ? z : max);
    }

    private static void WriteAnsi(IntPtr basePtr, int off, int max, string text)
    {
        byte[] b = new byte[max];
        byte[] src = Encoding.ASCII.GetBytes(text ?? "");
        Array.Copy(src, b, Math.Min(src.Length, max - 1));
        Marshal.Copy(b, 0, IntPtr.Add(basePtr, off), max);
    }

    public string ResolvePresentMonExePublic() => ResolvePresentMonExe();
    public string ResolvePresentMonExePublic(bool recheckMissing) => ResolvePresentMonExe(recheckMissing);

    public void StampActiveRigAndGameConfig(GamePerfSession sess, string? exeName)
    {
        try
        {
            var hw = _hwTv.GetHardwareTierProfile();
            sess.GpuProfile = sess.Source=="live" ? _learningCapture.GpuProfile : _hwTv.GetCurrentGpuProfile();
            sess.Resolution = $"{hw.ActiveWidth}×{hw.ActiveHeight}";
            sess.RefreshHz = hw.ActiveHz;
            sess.HighQosAnd1MsTimer = UniversalPlatformResolver.IsHighPrecisionTimerActive || NativeAutomationWatchersService.IsAnyGameActiveStatic;
            sess.RtssVrrCap = ReadGameOrDefaultRtssCap(exeName, hw.RecommendedVrrCap);

            string dispStateFile = Path.Combine(ProcessRunner.GameToolsDir, "active-display-mode.txt");
            string rawDisp = File.Exists(dispStateFile) ? File.ReadAllText(dispStateFile).Trim() : "Desk";
            sess.DisplayMode = hw.ActiveHz >= 360 ? "1080p 480Hz Esports" : (rawDisp.Equals("TV", StringComparison.OrdinalIgnoreCase) ? "4K TV" : "Desk OLED");

            try
            {
                string pOut = Process.RunAndCaptureText("powercfg.exe", ["/getactivescheme"], TimeSpan.FromMilliseconds(1500)).StandardOutput ?? "";
                sess.PowerPlan = pOut.Contains("e9a42b02", StringComparison.OrdinalIgnoreCase) || pOut.Contains("Ultimat", StringComparison.OrdinalIgnoreCase)
                    ? "Ultimate Performance"
                    : pOut.Contains("8c5e7fda", StringComparison.OrdinalIgnoreCase) || pOut.Contains("High", StringComparison.OrdinalIgnoreCase) || pOut.Contains("Höchst", StringComparison.OrdinalIgnoreCase)
                        ? "High Performance"
                        : "Balanced";
            }
            catch { sess.PowerPlan = "Ultimate Performance"; }

            sess.UpscalerAndMods = DetectInstalledModsForExe(exeName);
            var recentChanges = UnifiedChangeLedger.GetEntries(8);
            var latestActive = recentChanges.FirstOrDefault(c => !c.Reverted);
            sess.OptimizationEpoch = latestActive != null ? $"{latestActive.Id} ({latestActive.Timestamp})" : "baseline";
            sess.TweakSummary = latestActive != null
                ? $"{latestActive.Feature}: {latestActive.Target} → {latestActive.AfterValue}"
                : $"{sess.GpuProfile} • {sess.PowerPlan} • HighQoS";
            if (sess.FpsPerWatt <= 0 && sess.AvgGpuPower > 10 && sess.AvgFps > 0)
                sess.FpsPerWatt = Math.Round(sess.AvgFps / sess.AvgGpuPower, 3);
        }
        catch { }
    }

    public static (bool HasRtssVrrCap, int PrimaryCap, string CapSummary, bool FixAppliedAfterLastRun, string LatestFixAt) InspectLiveGameFixState(
        string? exeName,
        string? lastPlayedLocal)
    {
        if (string.IsNullOrWhiteSpace(exeName))
            return (false, 0, "", false, "");

        string cleanExe = exeName.Trim();
        string cfgName = cleanExe.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase) ? cleanExe : cleanExe + ".cfg";
        bool hasCap = false;
        int primaryCap = 0;
        string summary = "";
        DateTime latestFixLocal = DateTime.MinValue;

        // 1) Check SystemState\rtss-caps.json & GameTools\rtss-caps.json (supports BOTH "limits": { "4K240": 230, "FHD480": 460, "TV120": 116 } and "limit": 230)
        foreach (var rtssPath in new[]
        {
            Path.Combine(PcProfileManager.Current.ResolveSystemStateDir(), "rtss-caps.json"),
            Path.Combine(ProcessRunner.GameToolsDir, "rtss-caps.json")
        })
        {
            try
            {
                if (!File.Exists(rtssPath)) continue;
                DateTime fileWrite = File.GetLastWriteTime(rtssPath);
                var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(rtssPath));
                if (node?["caps"] is System.Text.Json.Nodes.JsonArray arr)
                {
                    foreach (var item in arr)
                    {
                        if (!string.Equals(item?["file"]?.GetValue<string>(), cfgName, StringComparison.OrdinalIgnoreCase))
                            continue;

                        if (item?["limits"] is System.Text.Json.Nodes.JsonObject limObj)
                        {
                            int c240 = limObj["4K240"]?.GetValue<int>() ?? 0;
                            int c480 = limObj["FHD480"]?.GetValue<int>() ?? 0;
                            int c120 = limObj["TV120"]?.GetValue<int>() ?? 0;
                            var vals = new[] { c240, c480, c120 }.Where(v => v > 0).ToList();
                            if (vals.Count > 0)
                            {
                                hasCap = true;
                                primaryCap = c240 > 0 ? c240 : vals[0];
                                summary = string.Join(" / ", vals) + " FPS";
                                if (fileWrite > latestFixLocal) latestFixLocal = fileWrite;
                                break;
                            }
                        }
                        int singleLim = item?["limit"]?.GetValue<int>() ?? 0;
                        if (singleLim > 0)
                        {
                            hasCap = true;
                            primaryCap = singleLim;
                            summary = $"{singleLim} FPS";
                            if (fileWrite > latestFixLocal) latestFixLocal = fileWrite;
                            break;
                        }
                    }
                }
                if (hasCap) break;
            }
            catch { }
        }

        // 2) Also check live RTSS Profiles\<exeName>.cfg
        try
        {
            string rtssProf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"RivaTuner Statistics Server\Profiles", cfgName);
            if (File.Exists(rtssProf))
            {
                DateTime profWrite = File.GetLastWriteTime(rtssProf);
                foreach (var line in File.ReadLines(rtssProf))
                {
                    if (line.StartsWith("FramerateLimit=", StringComparison.OrdinalIgnoreCase)
                        && int.TryParse(line["FramerateLimit=".Length..].Trim(), out int lim)
                        && lim > 0)
                    {
                        if (!hasCap)
                        {
                            hasCap = true;
                            primaryCap = lim;
                            summary = $"{lim} FPS (RTSS Profile)";
                        }
                        if (profWrite > latestFixLocal) latestFixLocal = profWrite;
                        break;
                    }
                }
            }
        }
        catch { }

        // 3) Check overlay-fixes-history.json for any recent fix applied to this exe
        try
        {
            string histPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "overlay-fixes-history.json");
            if (File.Exists(histPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(histPath));
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in doc.RootElement.EnumerateArray())
                    {
                        string ex = el.TryGetProperty("ExeName", out var e1) ? (e1.GetString() ?? "") : (el.TryGetProperty("exeName", out var e2) ? (e2.GetString() ?? "") : "");
                        if (!ex.Equals(cleanExe, StringComparison.OrdinalIgnoreCase)) continue;
                        string st = el.TryGetProperty("Status", out var s1) ? (s1.GetString() ?? "") : (el.TryGetProperty("status", out var s2) ? (s2.GetString() ?? "") : "");
                        if (st.Equals("reverted", StringComparison.OrdinalIgnoreCase)) continue;
                        string at = el.TryGetProperty("AppliedAt", out var a1) ? (a1.GetString() ?? "") : (el.TryGetProperty("appliedAt", out var a2) ? (a2.GetString() ?? "") : "");
                        if (DateTime.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsedFix) && parsedFix > latestFixLocal)
                            latestFixLocal = parsedFix;
                    }
                }
            }
        }
        catch { }

        bool appliedAfterRun = false;
        if (latestFixLocal > DateTime.MinValue && !string.IsNullOrWhiteSpace(lastPlayedLocal))
        {
            if (DateTime.TryParse(lastPlayedLocal, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var lastRunDt))
                appliedAfterRun = latestFixLocal > lastRunDt.AddMinutes(1);
        }

        string latestAtStr = latestFixLocal > DateTime.MinValue ? latestFixLocal.ToString("yyyy-MM-dd HH:mm") : "";
        return (hasCap, primaryCap, summary, appliedAfterRun, latestAtStr);
    }

    private static int ReadGameOrDefaultRtssCap(string? exeName, int fallbackVrrCap)
    {
        var st = InspectLiveGameFixState(exeName, null);
        return st.HasRtssVrrCap && st.PrimaryCap > 0 ? st.PrimaryCap : fallbackVrrCap;
    }

    private static string DetectInstalledModsForExe(string? exeName)
    {
        if (string.IsNullOrWhiteSpace(exeName)) return "Native";
        string stem = Path.GetFileNameWithoutExtension(exeName);
        var tags = new List<string>();
        void ProbeJson(string fileName, string badge)
        {
            try
            {
                string fp = Path.Combine(ProcessRunner.GameToolsDir, fileName);
                if (File.Exists(fp) && File.ReadAllText(fp).Contains(stem, StringComparison.OrdinalIgnoreCase))
                    tags.Add(badge);
            }
            catch { }
        }
        ProbeJson("optiscaler-installs.json", "OptiScaler");
        ProbeJson("hdr-installs.json", "RenoDX HDR");
        ProbeJson("specialk-hdr-installs.json", "SpecialK");
        ProbeJson("dxvk-installs.json", "DXVK");
        return tags.Count > 0 ? string.Join(" + ", tags) : "Native";
    }

    public List<GamePerfRecord> GetAllRecordsSnapshot()
    {
        lock (_lock)
        {
            return JsonSerializer.Deserialize<List<GamePerfRecord>>(
                JsonSerializer.Serialize(_stats.Values.OrderByDescending(x => x.LastPlayed).ToList(), JsonOpts),
                JsonOpts) ?? new List<GamePerfRecord>();
        }
    }

    public GamePerfRecord AddExternalBenchmarkSession(string exeName, string? gameName, GamePerfSession sess)
    {
        string cleanExe = string.IsNullOrWhiteSpace(exeName) ? "BenchmarkGame.exe" : exeName.Trim();
        if (string.IsNullOrWhiteSpace(sess.SessionId))
            sess.SessionId = Guid.NewGuid().ToString("N")[..12];
        if (string.IsNullOrWhiteSpace(sess.Date))
            sess.Date = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
        StampActiveRigAndGameConfig(sess, cleanExe);

        GamePerfRecord snapshot;
        lock (_lock)
        {
            if (!_stats.TryGetValue(cleanExe, out var rec))
            {
                rec = new GamePerfRecord
                {
                    ExeName = cleanExe,
                    GameName = !string.IsNullOrWhiteSpace(gameName) ? gameName.Trim() : PrettyGameName(cleanExe),
                    Api = sess.Api
                };
                _stats[cleanExe] = rec;
            }
            else if (!string.IsNullOrWhiteSpace(gameName))
            {
                rec.GameName = gameName.Trim();
            }
            MergeSession(rec, sess, _cfg.HotspotWarningC);
            snapshot = JsonSerializer.Deserialize<GamePerfRecord>(JsonSerializer.Serialize(rec, JsonOpts), JsonOpts)!;
        }
        SaveStats();
        try { OnSessionSaved?.Invoke(cleanExe, sess); } catch { }
        return snapshot;
    }

    public bool TagSessionLabel(string exeName, string sessionIdOrDate, string label)
    {
        if (string.IsNullOrWhiteSpace(exeName) || string.IsNullOrWhiteSpace(sessionIdOrDate)) return false;
        bool updated = false;
        lock (_lock)
        {
            if (_stats.TryGetValue(exeName.Trim(), out var rec))
            {
                var hit = rec.Sessions.FirstOrDefault(s =>
                    string.Equals(s.SessionId, sessionIdOrDate, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(s.Date, sessionIdOrDate, StringComparison.OrdinalIgnoreCase));
                if (hit != null)
                {
                    hit.Label = (label ?? "").Trim();
                    updated = true;
                }
            }
        }
        if (updated) SaveStats();
        return updated;
    }

    // =========================================================================
    // RTSS DIRECT USER-MODE RTSSHooks64.dll PROFILE / FRAMERATE LIMIT CONTROL
    // =========================================================================
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void RtssLoadProfileFn([MarshalAs(UnmanagedType.LPStr)] string lpProfile);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void RtssSaveProfileFn([MarshalAs(UnmanagedType.LPStr)] string lpProfile);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int RtssGetProfilePropertyFn([MarshalAs(UnmanagedType.LPStr)] string lpPropertyName, out int lpPropertyData, uint dwPropertySize);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int RtssSetProfilePropertyFn([MarshalAs(UnmanagedType.LPStr)] string lpPropertyName, ref int lpPropertyData, uint dwPropertySize);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void RtssUpdateProfilesFn();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint RtssSetFlagsFn(uint dwAnd, uint dwXor);

    private sealed record RtssHooksBindings(
        IntPtr ModuleHandle,
        string DllPath,
        RtssLoadProfileFn LoadProfile,
        RtssSaveProfileFn SaveProfile,
        RtssGetProfilePropertyFn GetProfileProperty,
        RtssSetProfilePropertyFn SetProfileProperty,
        RtssUpdateProfilesFn UpdateProfiles,
        RtssSetFlagsFn SetFlags);

    private static readonly Lock RtssHooksLock = new();
    private static RtssHooksBindings? _rtssHooksBindings;

    private static string ResolveRtssHooks64DllPath()
    {
        try
        {
            foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
            {
                foreach (var sub in new[] { @"SOFTWARE\WOW6432Node\Unwinder\RTSS", @"SOFTWARE\Unwinder\RTSS" })
                {
                    try
                    {
                        using var k = hive.OpenSubKey(sub, false);
                        string? raw = (k?.GetValue("InstallPath") ?? k?.GetValue("InstallDir"))?.ToString()?.Trim().Trim('"');
                        if (!string.IsNullOrWhiteSpace(raw))
                        {
                            string dir = File.Exists(raw) ? (Path.GetDirectoryName(raw) ?? "") : raw;
                            string cand = Path.Combine(dir, "RTSSHooks64.dll");
                            if (File.Exists(cand)) return cand;
                        }
                    }
                    catch { }
                }
            }
        }
        catch { }

        string rtssExe = UniversalPlatformResolver.ResolveToolExe("rtss");
        if (!string.IsNullOrWhiteSpace(rtssExe) && File.Exists(rtssExe))
        {
            string? dir = Path.GetDirectoryName(rtssExe);
            if (!string.IsNullOrEmpty(dir))
            {
                string cand = Path.Combine(dir, "RTSSHooks64.dll");
                if (File.Exists(cand)) return cand;
            }
        }

        string pf86Cand = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"RivaTuner Statistics Server\RTSSHooks64.dll");
        if (File.Exists(pf86Cand)) return pf86Cand;

        string portableCand = Path.Combine(ProcessRunner.GameToolsDir, @"RTSS\RTSSHooks64.dll");
        return File.Exists(portableCand) ? portableCand : "";
    }

    private static RtssHooksBindings? TryGetRtssHooksBindingsLocked()
    {
        if (!Environment.Is64BitProcess) return null;
        if (_rtssHooksBindings != null && File.Exists(_rtssHooksBindings.DllPath))
            return _rtssHooksBindings;

        string dllPath = ResolveRtssHooks64DllPath();
        if (string.IsNullOrWhiteSpace(dllPath) || !File.Exists(dllPath))
            return null;

        if (!NativeLibrary.TryLoad(dllPath, out IntPtr hMod) || hMod == IntPtr.Zero)
            return null;

        if (!NativeLibrary.TryGetExport(hMod, "LoadProfile", out IntPtr pLoad) ||
            !NativeLibrary.TryGetExport(hMod, "SaveProfile", out IntPtr pSave) ||
            !NativeLibrary.TryGetExport(hMod, "GetProfileProperty", out IntPtr pGetProp) ||
            !NativeLibrary.TryGetExport(hMod, "SetProfileProperty", out IntPtr pSetProp) ||
            !NativeLibrary.TryGetExport(hMod, "UpdateProfiles", out IntPtr pUpdate) ||
            !NativeLibrary.TryGetExport(hMod, "SetFlags", out IntPtr pSetFlags))
        {
            return null;
        }

        _rtssHooksBindings = new RtssHooksBindings(
            hMod,
            dllPath,
            Marshal.GetDelegateForFunctionPointer<RtssLoadProfileFn>(pLoad),
            Marshal.GetDelegateForFunctionPointer<RtssSaveProfileFn>(pSave),
            Marshal.GetDelegateForFunctionPointer<RtssGetProfilePropertyFn>(pGetProp),
            Marshal.GetDelegateForFunctionPointer<RtssSetProfilePropertyFn>(pSetProp),
            Marshal.GetDelegateForFunctionPointer<RtssUpdateProfilesFn>(pUpdate),
            Marshal.GetDelegateForFunctionPointer<RtssSetFlagsFn>(pSetFlags));
        return _rtssHooksBindings;
    }

    private static string NormalizeRtssProfileName(string? profileExeName)
    {
        string p = (profileExeName ?? "").Trim();
        if (string.IsNullOrEmpty(p) || p.Equals("Global", StringComparison.OrdinalIgnoreCase))
            return "";
        p = Path.GetFileName(p);
        if (p.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase))
            p = p[..^4];
        return p;
    }

    /// <summary>
    /// Applies a Global ("" / null / "Global") or per-game ("eldenring.exe") RTSS framerate limit directly in user mode
    /// via RTSSHooks64.dll exports with zero UAC prompt whenever RTSS is installed.
    /// </summary>
    public static bool TryApplyRtssFramerateLimitDirect(string? profileExeName, int fpsLimit, bool enableGlobal = true,int? expectedSessionLimit=null)
    {
        const uint RTSSHOOKSFLAG_LIMITER_DISABLED = 0x00000004u;
        int targetLimit = Math.Clamp(fpsLimit, 0, 1000);
        string profile = NormalizeRtssProfileName(profileExeName);

        lock (RtssHooksLock)
        {
            try
            {
                var hooks = TryGetRtssHooksBindingsLocked();
                if (hooks == null) return false;

                hooks.LoadProfile(profile);
                if(!enableGlobal && (string.IsNullOrEmpty(profile) || expectedSessionLimit is not (>0 and <=1000)
                    || hooks.GetProfileProperty("FramerateLimitDenominator",out int denominator,sizeof(int))==0 || denominator!=1
                    || hooks.GetProfileProperty("FramerateLimit",out int current,sizeof(int))==0 || current!=expectedSessionLimit))
                    return false;
                int setOk = hooks.SetProfileProperty("FramerateLimit", ref targetLimit, sizeof(int));
                if (setOk == 0) return false;

                int denom = 1;
                if(enableGlobal)_ = hooks.SetProfileProperty("FramerateLimitDenominator", ref denom, sizeof(int));
                hooks.SaveProfile(profile);

                // Ensure global RTSS limiter flag is enabled when applying a positive FPS cap while RTSS is running
                if (enableGlobal && targetLimit > 0 && ActiveProcessSnapshotService.IsProcessRunning("RTSS"))
                {
                    try { _ = hooks.SetFlags(~RTSSHOOKSFLAG_LIMITER_DISABLED, 0u); } catch { }
                }

                hooks.UpdateProfiles();

                // Verify persistence via fresh LoadProfile + GetProfileProperty so read-only Program Files ACLs report accurately
                hooks.LoadProfile(profile);
                if (hooks.GetProfileProperty("FramerateLimit", out int readBack, sizeof(int)) != 0 && readBack == targetLimit &&
                    hooks.GetProfileProperty("FramerateLimitDenominator",out int actualDenominator,sizeof(int))!=0 && actualDenominator==1)
                    return true;

                // Even if disk profile ACL prevented writing .cfg, check if Global/active hook state accepted setOk while RTSS is live
                return false;
            }
            catch
            {
                return false;
            }
        }
    }

    public static bool? ReadRtssProfileHookEnabled(string? profileExeName)
    {
        try
        {
            string profile = NormalizeRtssProfileName(profileExeName);
            if (string.IsNullOrEmpty(profile)) return null;
            string rtssDll = ResolveRtssHooks64DllPath();
            string profDir = !string.IsNullOrEmpty(rtssDll)
                ? Path.Combine(Path.GetDirectoryName(rtssDll) ?? "", "Profiles")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"RivaTuner Statistics Server\Profiles");
            string cfgPath = Path.Combine(profDir, profile + ".cfg");
            if (!File.Exists(cfgPath)) return null;
            string section = "";
            foreach (string line in File.ReadAllLines(cfgPath, Encoding.Latin1))
            {
                string t = line.Trim();
                if (t.StartsWith('[') && t.EndsWith(']')) { section = t[1..^1].Trim(); continue; }
                if (section.Equals("Hooking", StringComparison.OrdinalIgnoreCase) && t.StartsWith("EnableHooking=", StringComparison.OrdinalIgnoreCase))
                {
                    string v = t["EnableHooking=".Length..].Trim();
                    if (v == "0") return false;
                    if (v == "1") return true;
                }
            }
            return null;
        }
        catch { return null; }
    }

    public static string ApplyRtssProfileHookLines(string rawContent, bool enableHook, bool zeroLimitWhenDisabling = true)
    {
        string nl = rawContent.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        string hookVal = enableHook ? "1" : "0";
        var lines = string.IsNullOrEmpty(rawContent)
            ? new List<string>()
            : rawContent.Replace("\r\n", "\n").Split('\n').ToList();
        var outLines = new List<string>(lines.Count + 8);
        string section = "";
        bool sawHooking = false, wroteHook = false;
        bool sawOsd = false, wroteOsd = false;
        bool sawFramerate = false, wroteLimit = false;

        void FlushMissingInSection()
        {
            if (section.Equals("Hooking", StringComparison.OrdinalIgnoreCase) && !wroteHook) { outLines.Add($"EnableHooking={hookVal}"); wroteHook = true; }
            if (section.Equals("OSD", StringComparison.OrdinalIgnoreCase) && !wroteOsd) { outLines.Add($"EnableOSD={hookVal}"); wroteOsd = true; }
            if (!enableHook && zeroLimitWhenDisabling && section.Equals("Framerate", StringComparison.OrdinalIgnoreCase) && !wroteLimit) { outLines.Add("Limit=0"); wroteLimit = true; }
        }

        foreach (string line in lines)
        {
            string t = line.Trim();
            if (t.StartsWith('[') && t.EndsWith(']'))
            {
                FlushMissingInSection();
                section = t[1..^1].Trim();
                if (section.Equals("Hooking", StringComparison.OrdinalIgnoreCase)) sawHooking = true;
                else if (section.Equals("OSD", StringComparison.OrdinalIgnoreCase)) sawOsd = true;
                else if (section.Equals("Framerate", StringComparison.OrdinalIgnoreCase)) sawFramerate = true;
                outLines.Add(line);
                continue;
            }
            if (section.Equals("Hooking", StringComparison.OrdinalIgnoreCase) && t.StartsWith("EnableHooking=", StringComparison.OrdinalIgnoreCase))
            {
                outLines.Add($"EnableHooking={hookVal}");
                wroteHook = true;
            }
            else if (section.Equals("OSD", StringComparison.OrdinalIgnoreCase) && t.StartsWith("EnableOSD=", StringComparison.OrdinalIgnoreCase))
            {
                outLines.Add($"EnableOSD={hookVal}");
                wroteOsd = true;
            }
            else if (!enableHook && zeroLimitWhenDisabling && section.Equals("Framerate", StringComparison.OrdinalIgnoreCase) && t.StartsWith("Limit=", StringComparison.OrdinalIgnoreCase))
            {
                outLines.Add("Limit=0");
                wroteLimit = true;
            }
            else
            {
                outLines.Add(line);
            }
        }
        FlushMissingInSection();
        if (!sawHooking) { outLines.Add("[Hooking]"); outLines.Add($"EnableHooking={hookVal}"); }
        if (!sawOsd) { outLines.Add("[OSD]"); outLines.Add($"EnableOSD={hookVal}"); }
        if (!enableHook && zeroLimitWhenDisabling && !sawFramerate) { outLines.Add("[Framerate]"); outLines.Add("Limit=0"); }
        return string.Join(nl, outLines).TrimEnd('\r', '\n') + nl;
    }

    public static bool TrySetRtssProfileHookDirect(string? profileExeName, bool enableHook)
    {
        string profile = NormalizeRtssProfileName(profileExeName);
        if (string.IsNullOrEmpty(profile)) return false;
        lock (RtssHooksLock)
        {
            try
            {
                var hooks = TryGetRtssHooksBindingsLocked();
                if (hooks == null) return false;
                int val = enableHook ? 1 : 0;
                hooks.LoadProfile(profile);
                if (hooks.SetProfileProperty("EnableHooking", ref val, sizeof(int)) == 0) return false;
                hooks.SaveProfile(profile);
                hooks.UpdateProfiles();
                return ReadRtssProfileHookEnabled(profile) == enableHook;
            }
            catch { return false; }
        }
    }

    public static bool TryGetRtssFramerateLimitDirect(string? profileExeName, out int fpsLimit)
    {
        fpsLimit = 0;
        string profile = NormalizeRtssProfileName(profileExeName);
        lock (RtssHooksLock)
        {
            try
            {
                var hooks = TryGetRtssHooksBindingsLocked();
                if (hooks == null) return false;
                hooks.LoadProfile(profile);
                return hooks.GetProfileProperty("FramerateLimitDenominator",out int denominator,sizeof(int))!=0 && denominator==1
                    && hooks.GetProfileProperty("FramerateLimit", out fpsLimit, sizeof(int)) != 0;
            }
            catch
            {
                return false;
            }
        }
    }

    public void Dispose()
    {
        try { _cfxWatcher?.Dispose(); _cfxWatcher = null; } catch { }
        try { _cfxDebounceTimer?.Dispose(); _cfxDebounceTimer = null; } catch { }
        try { _cts?.Cancel(); } catch { }
        try { _overlayForm?.BeginInvoke(() => _overlayForm.Close()); } catch { }
        try { _uiThread?.Join(1500); } catch { }
        StopPresentMonSampler();
        ClearRtssOsdSlot(shutdown: true);
        FlushSession();
        _nativeGpu.Dispose();
        try { _cts?.Dispose(); } catch { }
    }
}

/// <summary>
/// Click-through, non-activating, topmost layered OLED glass HUD rendered via GDI+ (works on desktop, borderless games &amp; movies).
/// </summary>
internal static class OverlayHud
{
    internal sealed record Row(string Text,string Color,bool Large=false);
    private static string Clean(string text) => new(text.Select(c=>char.IsControl(c) || c is '<' or '>'?' ':c).Take(120).ToArray());
    internal static string Number(double? value,string suffix="",string format="0") =>
        value is { } n && double.IsFinite(n)?n.ToString(format,CultureInfo.InvariantCulture)+suffix:"—";
    internal static string Positive(double n,string suffix="",string format="0")=>Number(n>0?n:null,suffix,format);
    internal static List<Row> Rows(OverlayLiveSnapshot s,GameOverlayConfig c)
    {
        var rows=new List<Row>();
        bool game=s.IsGameActive;
        string mode=game?c.EffectiveMode(s.HudGameKey):c.Mode;
        if(mode=="Off" || (!game && !c.ShowDesktop))return rows;
        bool full=mode=="Full", mini=mode=="Minimal";
        string text=c.TextColor, accent=c.AccentColor, warn=c.WarningColor;
        string state=game?Clean(s.ActiveApp)+"  "+Clean(s.ActiveApi):s.BackgroundGame.Length>0?
            "FPS paused  ·  Background  "+Clean(s.BackgroundGame):"Desktop";
        string fps=s.LiveFps>0 && double.IsFinite(s.LiveFps)?Positive(s.LiveFps," FPS"):"FPS —";
        string pace=game && c.ShowPacing && s.LiveFps>0?
            $"   1% {Positive(s.Low1Fps)}   {Positive(s.FrameMs," ms","0.0")}":"";
        if(game)
        {
            string label=mini?"":state+"    ";
            if(full)rows.Add(new(state,accent));
            string source=s.CaptureState.Length>0?"   "+Clean(s.CaptureState):"";
            rows.Add(new((full?"":label)+fps+pace+(mini && s.LiveFps>0?"":source),s.LiveFps>0 && s.LiveFps<c.WarningFps?warn:accent,full));
            if(c.ShowPacing && !mini && s.SessionFrames>0)
                rows.Add(new($"AVG {Positive(s.AvgFps)}   0.1% {Positive(s.Low01Fps)}   P99 {Positive(s.P99Ms," ms","0.0")}   Spikes {s.Stutters}",text));
        }
        else rows.Add(new(state,accent));
        if(full)
        {
            var display=string.Join("   ",new[]{s.DisplayLabel,s.GpuTuningStatus,s.PcieGen.HasValue && s.PcieLanes.HasValue?$"PCIe {s.PcieGen}×{s.PcieLanes}":""}.Where(x=>!string.IsNullOrEmpty(x)));
            if(display!="")rows.Add(new(Clean(display),text));
        }
        if(c.ShowSensors)
        {
            if(c.ShowGpu)
            {
                rows.Add(new(s.GpuSensorText(),s.GpuHotSpot>=c.HotspotWarningC?warn:text));
                if(full)
                {
                    if(s.GpuClock.HasValue || s.GpuMemClockMhz.HasValue || s.GpuVoltageMv.HasValue)
                        rows.Add(new($"Core {Number(s.GpuClock," MHz")}   VRAM {Number(s.GpuMemClockMhz," MHz")}   {Number(s.GpuVoltageMv," mV")}",text));
                    if(s.GpuFanRpm.HasValue || s.GpuFanPct.HasValue || s.GpuPowerSource.Length>0)
                        rows.Add(new($"Fan {Number(s.GpuFanRpm," RPM")}   {Number(s.GpuFanPct,"%")}   {Clean(s.GpuPowerSource)}",text));
                }
            }
            if(c.ShowCpu)
            {
                rows.Add(new($"CPU {Number(s.CpuUtil??s.SysCpuPct,"%")}   Temp {Number(s.CpuTemp,"C")}   PPT {Number(s.CpuPpt," W")}   WHEA {s.WheaErrors?.ToString()??"—"}",
                    s.CpuTemp>=c.CpuWarningC || s.WheaErrors>0?warn:text));
                if(full && (s.CpuVrmTemp.HasValue || s.CpuPump.HasValue || s.Rail12V.HasValue))
                    rows.Add(new($"VRM {Number(s.CpuVrmTemp,"C")}   Pump {Number(s.CpuPump," RPM")}   +12V {Number(s.Rail12V," V","0.00")}",text));
            }
            if(!mini && c.ShowMemory)
            {
                static string Capacity(double used,double total)=>total>0?$"{used:0.0}/{total:0.0} GB":"—";
                rows.Add(new($"RAM {Capacity(s.SysRamUsedGb,s.SysRamTotalGb)}   VRAM {Capacity(s.VramUsedGb,s.VramTotalGb)}",text));
            }
            if(full && c.ShowProcesses)
            {
                if(s.TopVramStealers.Count>0)rows.Add(new("VRAM users   "+Clean(string.Join("   ",s.TopVramStealers.Take(3))),text));
                if(s.TopRamStealers.Count>0)rows.Add(new("RAM users   "+Clean(string.Join("   ",s.TopRamStealers.Take(3))),text));
            }
        }
        if(c.EnableAlerts && !string.IsNullOrWhiteSpace(s.ActiveAlert))
            rows.Add(new("! "+Clean(s.ActiveAlert),s.ActiveAlertLevel=="critical"?"#FF6159":warn));
        return rows;
    }
    internal static string ShortMirror(string text)
    {
        if(text.Length<=255)return text;
        var lines=text.Split('\n');
        // Keep the warning and FPS line ahead of optional sensors on older 255-byte slots.
        var result=new StringBuilder(255);
        foreach(var row in lines.OrderByDescending(row=>row.Contains(">! ",StringComparison.Ordinal))
            .ThenByDescending(row=>row.Contains(" FPS",StringComparison.Ordinal)))
        {
            int space=255-result.Length-(result.Length==0?0:1);
            string line=row;
            if(line.Length>space)
            {
                // Compact puts four spaces between the name/API and frame readings.
                // Trim the name first, preserving both color tags and the complete readings.
                int start=line.IndexOf('>')+1;
                int metrics=line.LastIndexOf("    ",StringComparison.Ordinal);
                int excess=line.Length-space;
                if(start<=0 || metrics-start<excess || !line.AsSpan(metrics).Contains(" FPS",StringComparison.Ordinal))continue;
                int nameEnd=line.LastIndexOf("  ",metrics-1,StringComparison.Ordinal);
                int end=nameEnd-start>=excess?nameEnd:metrics;
                line=line.Remove(end-excess,excess);
            }
            if(result.Length>0)result.Append('\n');
            result.Append(line);
        }
        return result.ToString();
    }
    internal static string Mirror(OverlayLiveSnapshot s,GameOverlayConfig c)
    {
        if(!s.IsGameActive)return "";
        return string.Join("\n",Rows(s,c).Select(row=>$"<C={row.Color[1..]}>{row.Text.Replace('—','-').Replace('·','|')}<C>"));
    }
}

internal sealed class GameOverlayForm : Form
{
    private OverlayLiveSnapshot _snap = new();
    private GameOverlayConfig _cfg = new();

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x00000008 /* TOPMOST */ | 0x00000020 /* TRANSPARENT */ | 0x00000080 /* TOOLWINDOW */ | 0x08000000 /* NOACTIVATE */;
            return cp;
        }
    }

    public GameOverlayForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        BackColor = Color.FromArgb(8, 11, 18);
        TransparencyKey = Color.Empty;
        StartPosition = FormStartPosition.Manual;
        Bounds = new Rectangle(16, 16, 360, 220);
        Opacity = 0.88;
        Visible = false;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr handle,out uint pid);
    private List<OverlayHud.Row> _rows=[];
    private bool _graph;
    private float _scale;
    public void ApplySnapshot(OverlayLiveSnapshot snap, GameOverlayConfig cfg)
    {
        if (!cfg.Enabled || !snap.ShowNative(cfg)) { if(Visible) Hide(); return; }
        var screen=Screen.PrimaryScreen;
        if(snap.IsGameActive)
        {
            var window=GetForegroundWindow();
            if(GetWindowThreadProcessId(window,out var pid)==0 || pid!=snap.ActiveProcessId){ if(Visible)Hide(); return; }
            screen=Screen.FromHandle(window);
        }
        _snap=snap;
        _cfg=cfg;
        _rows=OverlayHud.Rows(snap,cfg);
        var mode=snap.IsGameActive?cfg.EffectiveMode(snap.HudGameKey):cfg.Mode;
        _graph=mode=="Full" && cfg.ShowSparkline && snap.IsGameActive && snap.LiveFps>0 && snap.SparklineMs.Length>1;
        var area=screen?.Bounds??new Rectangle(0,0,1920,1080);
        int m=Math.Min(cfg.MarginPx,Math.Min(area.Width,area.Height)/6);
        int width=mode switch {"Full"=>534,"Compact"=>690,_=>460};
        int height=20+_rows.Sum(r=>r.Large?28:20)+(_graph?66:0);
        _scale=Math.Min(cfg.ScalePct/100f,Math.Min((area.Width-2*m)/(float)width,(area.Height-2*m)/(float)height));
        int w=(int)Math.Ceiling(width*_scale),h=(int)Math.Ceiling(height*_scale);
        int x=cfg.Corner.EndsWith("right",StringComparison.Ordinal)?area.Right-w-m:area.Left+m;
        int y=cfg.Corner.StartsWith("bottom",StringComparison.Ordinal)?area.Bottom-h-m:area.Top+m;
        var bounds=new Rectangle(x,y,w,h);
        if(Bounds!=bounds)Bounds=bounds;
        double opacity=cfg.OpacityPct/100.0;
        if(Math.Abs(Opacity-opacity)>.001)Opacity=opacity;
        if(!Visible)Show();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (_scale<=0)return;
        var g=e.Graphics;
        g.Clear(ColorTranslator.FromHtml(_cfg.PanelColor));
        g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.ScaleTransform(_scale,_scale);
        float width=Width/_scale;
        using var accent=new Pen(ColorTranslator.FromHtml(_cfg.AccentColor),1.2f);
        g.DrawRectangle(accent,1,1,width-2,Height/_scale-2);
        using var body=new Font("Segoe UI",13,FontStyle.Regular,GraphicsUnit.Pixel);
        using var emphasis=new Font("Segoe UI",16,FontStyle.Bold,GraphicsUnit.Pixel);
        using var format=new StringFormat {FormatFlags=StringFormatFlags.NoWrap,Trimming=StringTrimming.EllipsisCharacter,LineAlignment=StringAlignment.Center};
        float y=9;
        foreach(var row in _rows)
        {
            using var brush=new SolidBrush(ColorTranslator.FromHtml(row.Color));
            float height=row.Large?28:20;
            g.DrawString(row.Text,row.Large?emphasis:body,brush,new RectangleF(11,y,width-22,height),format);
            y+=height;
        }
        if(!_graph)return;
        using var label=new SolidBrush(ColorTranslator.FromHtml(_cfg.TextColor));
        g.DrawString($"Frame time    0–{_cfg.GraphCeilingMs} ms",body,label,11,y);
        y+=20;
        var frames=_snap.SparklineMs;
        float dx=(width-24)/(frames.Length-1);
        using var warn=new Pen(ColorTranslator.FromHtml(_cfg.WarningColor),1.8f);
        float Y(double value)=>y+44-44*(float)Math.Clamp(value/_cfg.GraphCeilingMs,0,1);
        for(int i=1;i<frames.Length;i++)
            if(double.IsFinite(frames[i-1]) && double.IsFinite(frames[i]))
                g.DrawLine(frames[i]>=_cfg.GraphCeilingMs?warn:accent,12+(i-1)*dx,Y(frames[i-1]),12+i*dx,Y(frames[i]));
    }
}
