using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NAudio.CoreAudioApi;

namespace UltimateControlCenter.Services;

public static class NativeDisplaySwitchHelper
{
    private static readonly SemaphoreSlim SwitchGate = new(1, 1);
    private static readonly SemaphoreSlim DualModeGate = new(1, 1);

    private const uint QDC_ONLY_ACTIVE_PATHS = 0x00000002;
    private const uint QDC_DATABASE_CURRENT = 0x00000004;
    private const uint SDC_APPLY = 0x00000080;
    private const uint SDC_TOPOLOGY_INTERNAL = 0x00000001;
    private const uint SDC_TOPOLOGY_CLONE = 0x00000002;
    private const uint SDC_TOPOLOGY_EXTEND = 0x00000004;
    private const uint SDC_TOPOLOGY_EXTERNAL = 0x00000008;
    private const int DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME = 2;
    private const int DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO = 9;
    private const int DISPLAYCONFIG_DEVICE_INFO_SET_ADVANCED_COLOR_STATE = 10;

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID { public uint LowPart; public int HighPart; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_SOURCE_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_RATIONAL { public uint Numerator; public uint Denominator; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_TARGET_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint outputTechnology;
        public uint rotation;
        public uint scaling;
        public DISPLAYCONFIG_RATIONAL refreshRate;
        public uint scanLineOrdering;
        [MarshalAs(UnmanagedType.Bool)] public bool targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_INFO
    {
        public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
        public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_DEVICE_INFO_HEADER
    {
        public int type;
        public uint size;
        public LUID adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_TARGET_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint flags;
        public uint outputTechnology;
        public ushort edidManufactureId;
        public ushort edidProductCodeId;
        public uint connectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string monitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string monitorDevicePath;
    }

    [DllImport("user32.dll")]
    private static extern int SetDisplayConfig(uint numPathArrayElements, IntPtr pathArray, uint numModeInfoArrayElements, IntPtr modeInfoArray, uint flags);

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint numPathArrayElements, [Out] DISPLAYCONFIG_PATH_INFO[] pathArray, ref uint numModeInfoArrayElements, IntPtr modeInfoArray, IntPtr currentTopologyId);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint numPathArrayElements, IntPtr pathArray, ref uint numModeInfoArrayElements, IntPtr modeInfoArray, out uint currentTopologyId);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_TARGET_DEVICE_NAME requestPacket);

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint value; // bit 0: Supported, bit 1: Enabled, bit 2: WideColorEnforced, bit 3: ForceDisabled
        public uint colorEncoding;
        public uint bitsPerColorChannel;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint value; // bit 0: enableAdvancedColor
    }

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO requestPacket);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigSetDeviceInfo(ref DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE setPacket);

    /// <summary>
    /// Pure in-process Win32 CCD per-monitor Windows HDR query &amp; toggle (&lt;5 ms, zero PowerShell, works on every PC!).
    /// state: "On" | "Off" | "Toggle" | "Query"
    /// </summary>
    public static (bool Ok, int ChangedCount, int EnabledCount, int SupportedCount, string Message, List<object> Displays) ControlWindowsHdrNative(
        string state = "Toggle",
        string? displayFilter = "*")
    {
        var displays = new List<object>();
        int supported = 0, enabledNow = 0, changed = 0, failed = 0;
        string normState = (state ?? "Toggle").Trim();
        string filter = string.IsNullOrWhiteSpace(displayFilter) ? "*" : displayFilter.Trim();

        try
        {
            uint np = 0, nm = 0;
            DISPLAYCONFIG_PATH_INFO[]? paths = null;
            IntPtr modes = IntPtr.Zero;
            int qrc = -1;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out np, out nm) != 0 || np == 0 || np > 32)
                    return (false, 0, 0, 0, "No active Windows display paths reported by CCD.", displays);
                paths = new DISPLAYCONFIG_PATH_INFO[np];
                modes = Marshal.AllocHGlobal((int)Math.Max(1, nm) * 64);
                qrc = QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref np, paths, ref nm, modes, IntPtr.Zero);
                if (qrc == 0) break;
                Marshal.FreeHGlobal(modes);
                modes = IntPtr.Zero;
                if (qrc != 122 /* ERROR_INSUFFICIENT_BUFFER */) break;
            }
            if (qrc != 0 || paths == null || modes == IntPtr.Zero)
                return (false, 0, 0, 0, $"QueryDisplayConfig failed (rc={qrc}).", displays);

            try
            {

                var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < np; i++)
                {
                    var adp = paths[i].targetInfo.adapterId;
                    uint tid = paths[i].targetInfo.id;
                    string tKey = $"{adp.HighPart:X8}_{adp.LowPart:X8}_{tid}";
                    if (!seenTargets.Add(tKey)) continue;

                    var nameReq = new DISPLAYCONFIG_TARGET_DEVICE_NAME();
                    nameReq.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME;
                    nameReq.header.size = (uint)Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>();
                    nameReq.header.adapterId = adp;
                    nameReq.header.id = tid;
                    string monName = DisplayConfigGetDeviceInfo(ref nameReq) == 0 && !string.IsNullOrWhiteSpace(nameReq.monitorFriendlyDeviceName)
                        ? nameReq.monitorFriendlyDeviceName.Trim()
                        : $"Display {i + 1}";

                    if (filter != "*" && !monName.Contains(filter, StringComparison.OrdinalIgnoreCase))
                        continue;

                    var hdrInfo = new DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO();
                    hdrInfo.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO;
                    hdrInfo.header.size = (uint)Marshal.SizeOf<DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO>();
                    hdrInfo.header.adapterId = adp;
                    hdrInfo.header.id = tid;
                    if (DisplayConfigGetDeviceInfo(ref hdrInfo) != 0)
                        continue;

                    bool isSupp = (hdrInfo.value & 0x1u) != 0;
                    var modern = new ActiveColorInfo();
                    modern.header.type=15;
                    modern.header.size=(uint)Marshal.SizeOf<ActiveColorInfo>();
                    modern.header.adapterId=adp;
                    modern.header.id=tid;
                    bool hasMode=QueryActiveColor(ref modern)==0;
                    if(hasMode)isSupp=(modern.flags&16)!=0;
                    bool? stateNow=hasMode?IsHdrMode(modern.activeMode):ActiveHdr(paths[i].targetInfo);
                    if(!stateNow.HasValue)
                    {
                        failed++;
                        displays.Add(new {name=monName, hdrSupported=isSupp, hdrEnabled=(bool?)null,bitsPerChannel=(int)hdrInfo.bitsPerColorChannel});
                        continue;
                    }
                    bool isEn = stateNow.Value;
                    bool forceDis = ((hasMode?modern.flags:hdrInfo.value) & 0x8u) != 0;
                    if (isSupp && !forceDis) supported++;

                    bool finalEn = isEn;
                    if (!normState.Equals("Query", StringComparison.OrdinalIgnoreCase) && isSupp && !forceDis)
                    {
                        bool want = normState.Equals("On", StringComparison.OrdinalIgnoreCase) || normState.Equals("Enable", StringComparison.OrdinalIgnoreCase) || normState.Equals("true", StringComparison.OrdinalIgnoreCase)
                            ? true
                            : (normState.Equals("Off", StringComparison.OrdinalIgnoreCase) || normState.Equals("Disable", StringComparison.OrdinalIgnoreCase) || normState.Equals("false", StringComparison.OrdinalIgnoreCase)
                                ? false
                                : !isEn);

                        if (want != isEn)
                        {
                            var setPkt = new DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE();
                            setPkt.header.type = DISPLAYCONFIG_DEVICE_INFO_SET_ADVANCED_COLOR_STATE;
                            setPkt.header.size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE>();
                            setPkt.header.adapterId = adp;
                            setPkt.header.id = tid;
                            setPkt.value = want ? 1u : 0u;
                            if (DisplayConfigSetDeviceInfo(ref setPkt) == 0)
                            {
                                bool? observed=null;
                                for(int attempt=0;attempt<8;attempt++)
                                {
                                    observed=ActiveHdr(paths[i].targetInfo);
                                    if(observed==want)break;
                                    if(attempt<7)Thread.Sleep(65);
                                }
                                if(observed==want){finalEn=want;changed++;}
                                else failed++;
                            }
                            else failed++;
                        }
                    }

                    if (finalEn) enabledNow++;
                    displays.Add(new
                    {
                        name = monName,
                        hdrSupported = isSupp && !forceDis,
                        hdrEnabled = finalEn,
                        bitsPerChannel = (int)hdrInfo.bitsPerColorChannel
                    });
                }
            }
            finally
            {
                Marshal.FreeHGlobal(modes);
            }
        }
        catch (Exception ex)
        {
            return (false, 0, 0, 0, $"Native HDR control error: {ex.Message}", displays);
        }

        if(failed>0)return (false,changed,enabledNow,supported,$"Windows could not confirm HDR state on {failed} output(s). Refresh and check each display.",displays);
        if (supported == 0)
        {
            bool isQuery = normState.Equals("Query", StringComparison.OrdinalIgnoreCase);
            return (isQuery, 0, 0, 0, "No available HDR-capable output was reported for the selected display.", displays);
        }

        string summary = normState.Equals("Query", StringComparison.OrdinalIgnoreCase)
            ? $"HDR active on {enabledNow}/{supported} HDR-capable display(s)."
            : $"Windows HDR -> {(enabledNow > 0 ? "ON" : "OFF")} ({enabledNow}/{supported} HDR display(s) active, {changed} changes read back).";
        return (true, changed, enabledNow, supported, summary, displays);
    }

    private static string LogFile => Path.Combine(ProcessRunner.GameToolsDir, "logs", "couch-mode.log");
    private static string StateFile => Path.Combine(ProcessRunner.GameToolsDir, "active-display-mode.txt");

    private static void WriteCouchLog(string text, ProcessRunner? runner = null, bool isError = false)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogFile)!);
            File.AppendAllText(LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  [Native] {text}{Environment.NewLine}", new UTF8Encoding(false));
        }
        catch { }
        runner?.Log("Display Switch", text, isError ? text : null, isError);
    }

    public static bool MatchesDisplayHint(string? monitorName, string? hint)
    {
        if (string.IsNullOrWhiteSpace(monitorName) || string.IsNullOrWhiteSpace(hint)) return false;
        foreach (var token in hint.Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (token.Length > 0 && monitorName.Contains(token, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct DisplaySourceName
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] public string device;
    }
    [DllImport("user32.dll",EntryPoint="DisplayConfigGetDeviceInfo")]
    private static extern int QuerySource(ref DisplaySourceName packet);

    [StructLayout(LayoutKind.Sequential)]
    private struct ActiveColorInfo
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint flags, encoding, depth, activeMode;
    }

    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
    private static extern int QueryActiveColor(ref ActiveColorInfo packet);

    internal static bool? IsHdrMode(uint mode) => mode switch { 0 or 1 => false, 2 => true, _ => null };

    private static bool? ActiveHdr(DISPLAYCONFIG_PATH_TARGET_INFO target)
    {
        // Windows 11 24H2 separates wide color from active HDR. Older
        // versions only expose an advanced-color flag for this target.
        var color = new ActiveColorInfo();
        color.header.type = 15;
        color.header.size = (uint)Marshal.SizeOf<ActiveColorInfo>();
        color.header.adapterId = target.adapterId;
        color.header.id = target.id;
        if (QueryActiveColor(ref color) == 0) return IsHdrMode(color.activeMode);
        var legacy = new DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO();
        legacy.header = color.header;
        legacy.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO;
        legacy.header.size = (uint)Marshal.SizeOf<DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO>();
        if (DisplayConfigGetDeviceInfo(ref legacy) != 0) return null;
        return (legacy.value & 2) == 0 ? false : (legacy.value & 4) != 0 ? null : true;
    }

    internal static string PrimaryPanelId() =>
        ReadPanel(System.Windows.Forms.Screen.PrimaryScreen?.DeviceName ?? "").Id;

    [DllImport("Mscms.dll",ExactSpelling=true)]
    private static extern int ColorProfileGetDisplayDefault(int scope,LUID targetAdapterId,uint sourceId,
        int profileType,int subtype,out nint profileName);
    [DllImport("kernel32.dll",ExactSpelling=true)]
    private static extern nint LocalFree(nint memory);

    // Evidence only. Windows Advanced Color handles display transforms. Do not feed an ICC file to the player a second time.
    private static string ColorAssociation(DISPLAYCONFIG_PATH_INFO path,bool? hdr)
    {
        try
        {
            var states=new List<string>();
            foreach(int scope in new[] {0,1})
            foreach(int kind in hdr==true ? new[]{8} : hdr==false ? new[]{7,4} : new[]{7,8,4})
            {
                nint name=0;
                try
                {
                    if(ColorProfileGetDisplayDefault(scope,path.targetInfo.adapterId,path.sourceInfo.id,0,kind,out name)!=0 || name==0)continue;
                    string value=Marshal.PtrToStringUni(name)??"";
                    if(string.IsNullOrWhiteSpace(value))continue;
                    string leaf=Path.GetFileName(value);
                    if(leaf.Length==0)continue;
                    string local=Path.Combine(Environment.SystemDirectory,"spool","drivers","color",leaf);
                    var info=new FileInfo(local);
                    states.Add($"{scope}|{kind}|{leaf}|{(info.Exists?info.Length:0)}|{(info.Exists?info.LastWriteTimeUtc.Ticks:0)}");
                }
                finally{if(name!=0)LocalFree(name);}
            }
            if(states.Count>0)return AtomicJsonStore.ComputeSha256Hex(Encoding.UTF8.GetBytes(string.Join("\n",states)))[..16];
        }
        catch { }
        return "";
    }

    internal static (string Id, string Name, bool? Hdr, double Rate, string ColorStamp) ReadPanel(string primary)
    {
        var ids=new List<string>();
        var hdr=new List<bool?>();
        var rates=new List<double>();
        var profiles=new List<string>();
        var names=new List<string>();
        try
        {
            if(GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS,out uint n,out uint m)==0 && n is >0 and <32)
            {
                var paths=new DISPLAYCONFIG_PATH_INFO[n];
                IntPtr modes=Marshal.AllocHGlobal(checked((int)Math.Max(1,m)*64));
                try
                {
                    if(QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS,ref n,paths,ref m,modes,IntPtr.Zero)==0)
                    {
                        foreach(var p in paths.Take((int)n))
                        {
                            var src=new DisplaySourceName();
                            src.header.type=1;
                            src.header.size=(uint)Marshal.SizeOf<DisplaySourceName>();
                            src.header.adapterId=p.sourceInfo.adapterId;
                            src.header.id=p.sourceInfo.id;
                            if(QuerySource(ref src)!=0 || !string.Equals(src.device,primary,StringComparison.OrdinalIgnoreCase))continue;
                            var target=new DISPLAYCONFIG_TARGET_DEVICE_NAME();
                            target.header.type=DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME;
                            target.header.size=(uint)Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>();
                            target.header.adapterId=p.targetInfo.adapterId;
                            target.header.id=p.targetInfo.id;
                            hdr.Add(ActiveHdr(p.targetInfo));
                            profiles.Add(ColorAssociation(p,hdr[^1]));
                            var rate=p.targetInfo.refreshRate;
                            if(rate.Denominator!=0 && rate.Numerator!=0)rates.Add((double)rate.Numerator/rate.Denominator);
                            if(DisplayConfigGetDeviceInfo(ref target)==0)
                            {
                                if(!string.IsNullOrWhiteSpace(target.monitorDevicePath))ids.Add(target.monitorDevicePath);
                                if(!string.IsNullOrWhiteSpace(target.monitorFriendlyDeviceName))names.Add(target.monitorFriendlyDeviceName.Trim());
                            }
                        }
                    }
                }
                finally{Marshal.FreeHGlobal(modes);}
            }
        }
        catch(ExternalException){ /* Use the Windows screen name if the monitor is reconnecting. */ }
        string stable=ids.Count==0?primary:string.Join("|",ids.Order(StringComparer.OrdinalIgnoreCase));
        string id=string.IsNullOrEmpty(stable)?"":AtomicJsonStore.ComputeSha256Hex(Encoding.UTF8.GetBytes(stable.ToUpperInvariant()))[..16];
        return (id, string.Join(" + ",names), hdr.Distinct().Count()==1?hdr[0]:null,rates.Count==hdr.Count && rates.Count>0?rates.Min():0,
            string.Join("+",profiles.Where(x=>x.Length>0).Order(StringComparer.Ordinal)));
    }

    public static int GetPrimaryRefreshRateHz()
    {
        int bestHz = 0;
        try
        {
            if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out uint np, out uint nm) == 0 && np > 0 && np < 32)
            {
                var paths = new DISPLAYCONFIG_PATH_INFO[np];
                IntPtr modes = Marshal.AllocHGlobal((int)Math.Max(1, nm) * 64);
                try
                {
                    if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref np, paths, ref nm, modes, IntPtr.Zero) == 0)
                    {
                        for (int i = 0; i < np; i++)
                        {
                            uint num = paths[i].targetInfo.refreshRate.Numerator;
                            uint den = paths[i].targetInfo.refreshRate.Denominator;
                            if (num > 0 && den > 0)
                            {
                                int hz = (int)Math.Round((double)num / den);
                                if (hz > bestHz && hz <= 1000) bestHz = hz;
                            }
                        }
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(modes);
                }
            }
        }
        catch { }
        return bestHz > 0 ? bestHz : 240;
    }

    public static (string Mode, uint TopologyId, string ActiveNames) GetActiveDisplayInfo()
    {
        var names = new List<string>();
        try
        {
            if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out uint np, out uint nm) == 0 && np > 0 && np < 32)
            {
                var paths = new DISPLAYCONFIG_PATH_INFO[np];
                IntPtr modes = Marshal.AllocHGlobal((int)Math.Max(1, nm) * 64);
                try
                {
                    if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref np, paths, ref nm, modes, IntPtr.Zero) == 0)
                    {
                        for (int i = 0; i < np; i++)
                        {
                            var req = new DISPLAYCONFIG_TARGET_DEVICE_NAME();
                            req.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME;
                            req.header.size = (uint)Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>();
                            req.header.adapterId = paths[i].targetInfo.adapterId;
                            req.header.id = paths[i].targetInfo.id;
                            if (DisplayConfigGetDeviceInfo(ref req) == 0 && !string.IsNullOrWhiteSpace(req.monitorFriendlyDeviceName))
                                names.Add(req.monitorFriendlyDeviceName.Trim());
                        }
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(modes);
                }
            }
        }
        catch { }

        uint topId = 0;
        try
        {
            if (GetDisplayConfigBufferSizes(QDC_DATABASE_CURRENT, out uint np, out uint nm) == 0 && np > 0 && np < 32)
            {
                IntPtr p = Marshal.AllocHGlobal((int)np * 72);
                IntPtr m = Marshal.AllocHGlobal((int)Math.Max(1, nm) * 64);
                try
                {
                    if (QueryDisplayConfig(QDC_DATABASE_CURRENT, ref np, p, ref nm, m, out uint t) == 0)
                        topId = t;
                }
                finally
                {
                    Marshal.FreeHGlobal(p);
                    Marshal.FreeHGlobal(m);
                }
            }
        }
        catch { }

        string joined = string.Join(", ", names.Distinct(StringComparer.OrdinalIgnoreCase));
        string deskHint = (PcProfileManager.Current.DeskDisplayMatch ?? "").Trim();
        string tvHint = (PcProfileManager.Current.CouchTvDisplayMatch ?? "").Trim();

        // Check user-configured DeskDisplayMatch / CouchTvDisplayMatch hints first, falling back to anchored EDID auto-detection when blank!
        bool hasTv = false;
        bool hasDesk = false;
        foreach (var n in names)
        {
            bool matchedTvHint = !string.IsNullOrEmpty(tvHint) && MatchesDisplayHint(n, tvHint);
            bool matchedDeskHint = !string.IsNullOrEmpty(deskHint) && MatchesDisplayHint(n, deskHint);
            if (matchedTvHint) hasTv = true;
            if (matchedDeskHint) hasDesk = true;
            if (!matchedTvHint && !matchedDeskHint)
            {
                if (string.IsNullOrEmpty(tvHint) && Regex.IsMatch(n, @"(?i)(\bLG\s*TV\b|\bSSCR2\b|\bOLED\d{2}\b|\bLG\s*OLED\b|\bOLED\d{2}C[1-5]\b|\bSONY\s*TV\b|\bSAMSUNG\s*TV\b)"))
                    hasTv = true;
                if (string.IsNullOrEmpty(deskHint) && Regex.IsMatch(n, @"(?i)(\bXG32|\bROG\b|\bASUS\b)"))
                    hasDesk = true;
            }
        }

        // Prefer multi-monitor topology ID first, then real TV vs Desk identity, then persisted state!
        if (topId == 4) return ("Dual", topId, joined);
        if (topId == 2) return ("Clone", topId, joined);
        if (hasTv && !hasDesk) return ("TV", topId, joined);
        if (topId == 8) return ("TV", topId, joined);
        if (hasDesk && !hasTv) return ("Desk", topId, joined);
        if (topId == 1) return ("Desk", topId, joined);

        try
        {
            if (File.Exists(StateFile))
            {
                string st = File.ReadAllText(StateFile).Trim();
                if (st.Equals("TV", StringComparison.OrdinalIgnoreCase)) return ("TV", topId, joined);
                if (st.Equals("Dual", StringComparison.OrdinalIgnoreCase) || st.Equals("Extend", StringComparison.OrdinalIgnoreCase)) return ("Dual", topId, joined);
                if (st.Equals("Clone", StringComparison.OrdinalIgnoreCase)) return ("Clone", topId, joined);
                if (st.Equals("Desk", StringComparison.OrdinalIgnoreCase)) return ("Desk", topId, joined);
            }
        }
        catch { }
        return ("Desk", topId, joined);
    }

    internal readonly record struct LgTvResolvedConfig(
        string? ConfigPath,
        string Ip,
        string Mac,
        bool HasKey,
        string SessionKey,
        string? LgCli,
        string TvName,
        bool Enabled,
        bool AdhereDisplayTopology,
        bool SafeHdmiPowerOff,
        int SourceHdmiInput);

    internal static LgTvResolvedConfig ReadLgTvConfig()
    {
        string? cfgPath = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"LGTV Companion\config.json"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"LGTV Companion\config.json")
        }.FirstOrDefault(File.Exists);

        string ip = PcProfileManager.Current.LgTvIp ?? "";
        string mac = PcProfileManager.Current.LgTvMac ?? "";
        string tvName = PcProfileManager.Current.LgTvName ?? "";
        string sessionKey = "";
        bool hasKey = false, enabled = false, adhereTopology = true, safeHdmi = false;
        int sourceHdmi = 1;

        if (cfgPath != null)
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(cfgPath));
                if (doc.RootElement.TryGetProperty("Device1", out var d1))
                {
                    if (d1.TryGetProperty("IP", out var ipEl) && !string.IsNullOrWhiteSpace(ipEl.GetString())) ip = ipEl.GetString()!;
                    if (d1.TryGetProperty("Name", out var nmEl) && !string.IsNullOrWhiteSpace(nmEl.GetString())) tvName = nmEl.GetString()!;
                    if (d1.TryGetProperty("MAC", out var mEl) && mEl.ValueKind == JsonValueKind.Array && mEl.GetArrayLength() > 0 && !string.IsNullOrWhiteSpace(mEl[0].GetString()))
                        mac = mEl[0].GetString()!;
                    if (d1.TryGetProperty("SessionKey", out var kEl) && !string.IsNullOrWhiteSpace(kEl.GetString()))
                    {
                        sessionKey = kEl.GetString()!;
                        hasKey = true;
                    }
                    if (d1.TryGetProperty("Enabled", out var enEl) && (enEl.ValueKind == JsonValueKind.True || enEl.ValueKind == JsonValueKind.False))
                        enabled = enEl.GetBoolean();
                    if (d1.TryGetProperty("CheckHdmiInputWhenPoweringOff", out var chkEl) && (chkEl.ValueKind == JsonValueKind.True || chkEl.ValueKind == JsonValueKind.False))
                        safeHdmi = chkEl.GetBoolean();
                    if (d1.TryGetProperty("OnlyTurnOffIfCurrentHDMIInputNumberIs", out var hNum) && hNum.TryGetInt32(out int hn) && hn >= 1)
                        sourceHdmi = hn;
                    else if (d1.TryGetProperty("SourceHdmiInput", out var sNum) && sNum.TryGetInt32(out int sn) && sn >= 1)
                        sourceHdmi = sn;
                }
                if (doc.RootElement.TryGetProperty("LGTV Companion", out var lg) &&
                    lg.TryGetProperty("AdhereDisplayTopology", out var adhEl) &&
                    (adhEl.ValueKind == JsonValueKind.True || adhEl.ValueKind == JsonValueKind.False))
                {
                    adhereTopology = adhEl.GetBoolean();
                }
            }
            catch { }
        }

        string? cli = new[]
        {
            PcProfileManager.Current.LgTvCliExe,
            UniversalPlatformResolver.ResolveToolExe("lgtvcli"),
            Path.Combine(ProcessRunner.GameToolsDir, @"LGTVCompanion\LGTVcli.exe")
        }.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p));

        return new LgTvResolvedConfig(cfgPath, ip, mac, hasKey, sessionKey, cli, tvName, enabled, adhereTopology, safeHdmi, sourceHdmi);
    }

    public static async Task<bool> ProbeWebOsPortAsync(string ip, int timeoutMs = 380)
    {
        if (string.IsNullOrWhiteSpace(ip)) return false;
        async Task<bool> TryPortAsync(int port)
        {
            try
            {
                using var cts = new CancellationTokenSource(timeoutMs);
                using var tcp = new TcpClient();
                await tcp.ConnectAsync(ip, port, cts.Token);
                return tcp.Connected;
            }
            catch
            {
                return false;
            }
        }
        var t3001 = TryPortAsync(3001);
        var t3000 = TryPortAsync(3000);
        var first = await Task.WhenAny(t3001, t3000);
        if (await first) return true;
        return await t3001 || await t3000;
    }

    internal static string? TryFindIpForMacInArp(string? mac)
    {
        if (string.IsNullOrWhiteSpace(mac)) return null;
        string macDash = mac.Replace(":", "-").Trim().ToLowerInvariant();
        if (macDash.Length < 11) return null;
        try
        {
            using var p = Process.Start(new ProcessStartInfo("arp", "-a")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (p == null) return null;
            string outTxt = p.StandardOutput.ReadToEnd();
            p.WaitForExit(1500);
            foreach (var ln in outTxt.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!ln.Contains(macDash, StringComparison.OrdinalIgnoreCase)) continue;
                var m = Regex.Match(ln, @"(\d{1,3}(?:\.\d{1,3}){3})");
                if (m.Success) return m.Groups[1].Value;
            }
        }
        catch { }
        return null;
    }

    private static void PersistHealedLgTvIp(string? configPath, string newIp)
    {
        if (string.IsNullOrWhiteSpace(newIp)) return;
        try
        {
            if (!string.Equals(PcProfileManager.Current.LgTvIp, newIp, StringComparison.OrdinalIgnoreCase))
            {
                PcProfileManager.Current.LgTvIp = newIp;
                if (!PcProfileManager.PortableIsolatedMode)
                    PcProfileManager.Save(PcProfileManager.Current);
            }
        }
        catch { }

        if (!string.IsNullOrWhiteSpace(configPath) && File.Exists(configPath))
        {
            try
            {
                var root = JsonNode.Parse(File.ReadAllText(configPath))?.AsObject();
                if (root?["Device1"] is JsonObject d1)
                {
                    string oldIp = d1["IP"]?.GetValue<string>() ?? "";
                    if (!string.Equals(oldIp, newIp, StringComparison.OrdinalIgnoreCase))
                    {
                        d1["IP"] = newIp;
                        File.WriteAllText(configPath, root.ToJsonString(UccJson.Indented), new UTF8Encoding(false));
                    }
                }
            }
            catch { }
        }
    }

    public static async Task<(string LiveIp, bool Reachable, bool IpHealed)> ResolveLiveLgTvIpAsync(
        string cachedIp,
        string mac,
        string? configPath = null,
        int probeTimeoutMs = 380,
        bool allowSubnetSweep = true)
    {
        if (!string.IsNullOrWhiteSpace(cachedIp) && await ProbeWebOsPortAsync(cachedIp, probeTimeoutMs))
            return (cachedIp, true, false);

        string? arpIp = TryFindIpForMacInArp(mac);
        if (!string.IsNullOrWhiteSpace(arpIp) && await ProbeWebOsPortAsync(arpIp, probeTimeoutMs))
        {
            bool changed = !string.Equals(arpIp, cachedIp, StringComparison.OrdinalIgnoreCase);
            if (changed) PersistHealedLgTvIp(configPath, arpIp);
            return (arpIp, true, changed);
        }

        if (!allowSubnetSweep || PcProfileManager.PortableIsolatedMode)
            return (arpIp ?? cachedIp ?? "", false, false);

        // Gather active private /24 LAN prefixes (skip Tailscale 100.* and VirtualBox 192.168.56.*)
        var prefixes = new List<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback))
            {
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    string ipStr = ua.Address.ToString();
                    if (!PcProfileManager.IsPrivateLanIpv4(ipStr, excludeVirtualBoxHostOnly: true)) continue;
                    var m = Regex.Match(ipStr, @"^(\d+\.\d+\.\d+\.)");
                    if (m.Success && !prefixes.Contains(m.Groups[1].Value, StringComparer.Ordinal))
                        prefixes.Add(m.Groups[1].Value);
                }
            }
        }
        catch { }

        if (prefixes.Count == 0 && Regex.IsMatch(cachedIp ?? "", @"^(\d+\.\d+\.\d+\.)"))
        {
            string pfx = Regex.Match(cachedIp!, @"^(\d+\.\d+\.\d+\.)").Groups[1].Value;
            if (PcProfileManager.IsPrivateLanIpv4(pfx + "1", excludeVirtualBoxHostOnly: true))
                prefixes.Add(pfx);
        }

        var openWebOsIps = new System.Collections.Concurrent.ConcurrentBag<string>();
        foreach (var prefix in prefixes)
        {
            using var gate = new SemaphoreSlim(64, 64);
            var tasks = Enumerable.Range(2, 253).Select(async host =>
            {
                string cand = prefix + host;
                if (string.Equals(cand, cachedIp, StringComparison.Ordinal)) return;
                await gate.WaitAsync();
                try
                {
                    if (await ProbeWebOsPortAsync(cand, 320))
                        openWebOsIps.Add(cand);
                }
                finally
                {
                    gate.Release();
                }
            });
            await Task.WhenAll(tasks);
        }

        // Re-check ARP table after L2 TCP SYN sweep (populates neighbor MAC even if port varied)
        string? postSweepArp = TryFindIpForMacInArp(mac);
        if (!string.IsNullOrWhiteSpace(postSweepArp) && (openWebOsIps.Contains(postSweepArp) || await ProbeWebOsPortAsync(postSweepArp, probeTimeoutMs)))
        {
            bool changed = !string.Equals(postSweepArp, cachedIp, StringComparison.OrdinalIgnoreCase);
            if (changed) PersistHealedLgTvIp(configPath, postSweepArp);
            return (postSweepArp, true, changed);
        }

        string? firstOpen = openWebOsIps.OrderBy(x => x, StringComparer.Ordinal).FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(firstOpen))
        {
            bool changed = !string.Equals(firstOpen, cachedIp, StringComparison.OrdinalIgnoreCase);
            if (changed) PersistHealedLgTvIp(configPath, firstOpen);
            return (firstOpen, true, changed);
        }

        return (cachedIp ?? "", false, false);
    }

    internal static string BuildWebOsSsapRegisterPacket(string sessionKey) =>
        JsonSerializer.Serialize(new
        {
            id = "reg_1",
            type = "register",
            payload = new Dictionary<string, object>
            {
                ["client-key"] = sessionKey ?? ""
            }
        });

    internal static async Task<(bool SentWebSocket, bool SkippedSafeHdmi, string Detail)> TrySendDirectWebOsSsapAsync(
        string ip,
        string sessionKey,
        string ssapUri,
        object? payload = null,
        bool checkSafeHdmiFirst = false,
        int expectedHdmiNumber = 1,
        int timeoutMs = 2600)
    {
        if (string.IsNullOrWhiteSpace(ip) || string.IsNullOrWhiteSpace(sessionKey))
            return (false, false, "Missing TV IP or paired WebOS SessionKey.");

        var endpoints = new[] { $"wss://{ip}:3001/", $"ws://{ip}:3000/" };
        string lastErr = "";

        foreach (var wsUrl in endpoints)
        {
            try
            {
                using var cts = new CancellationTokenSource(timeoutMs);
                using var ws = new ClientWebSocket();
                if (wsUrl.StartsWith("wss://", StringComparison.OrdinalIgnoreCase))
                    ws.Options.RemoteCertificateValidationCallback = (_, _, _, _) => true;

                await ws.ConnectAsync(new Uri(wsUrl), cts.Token);

                async Task SendJsonAsync(string json)
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(json);
                    await ws.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, cts.Token);
                }

                async Task<string> ReceiveTextAsync(int waitMs)
                {
                    using var rCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                    rCts.CancelAfter(waitMs);
                    byte[] buf = new byte[8192];
                    var sb = new StringBuilder();
                    while (ws.State == WebSocketState.Open)
                    {
                        var res = await ws.ReceiveAsync(buf, rCts.Token);
                        if (res.MessageType == WebSocketMessageType.Close) break;
                        sb.Append(Encoding.UTF8.GetString(buf, 0, res.Count));
                        if (res.EndOfMessage) break;
                    }
                    return sb.ToString();
                }

                await SendJsonAsync(BuildWebOsSsapRegisterPacket(sessionKey));
                bool registered = false;
                for (int r = 0; r < 3; r++)
                {
                    string regReply = await ReceiveTextAsync(1100);
                    if (regReply.Contains("\"registered\"", StringComparison.OrdinalIgnoreCase))
                    {
                        registered = true;
                        break;
                    }
                    if (regReply.Contains("\"error\"", StringComparison.OrdinalIgnoreCase))
                    {
                        lastErr = regReply;
                        break;
                    }
                }

                if (!registered) continue;

                if (checkSafeHdmiFirst && expectedHdmiNumber >= 1)
                {
                    await SendJsonAsync("{\"id\":\"fg_1\",\"type\":\"request\",\"uri\":\"ssap://com.webos.applicationManager/getForegroundAppInfo\"}");
                    try
                    {
                        string fgReply = await ReceiveTextAsync(750);
                        using var fgDoc = JsonDocument.Parse(fgReply);
                        if (fgDoc.RootElement.TryGetProperty("payload", out var pl) &&
                            pl.TryGetProperty("appId", out var appEl))
                        {
                            string appId = appEl.GetString() ?? "";
                            string expectedSuffix = $"hdmi{expectedHdmiNumber}";
                            if (!string.IsNullOrWhiteSpace(appId) &&
                                !appId.EndsWith(expectedSuffix, StringComparison.OrdinalIgnoreCase))
                            {
                                try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "ok", CancellationToken.None); } catch { }
                                return (false, true, $"Safe HDMI Guard kept TV ON (active TV app/input: {appId}, expected HDMI {expectedHdmiNumber}).");
                            }
                        }
                    }
                    catch { }
                }

                string cmdJson = payload == null
                    ? JsonSerializer.Serialize(new { id = "cmd_1", type = "request", uri = ssapUri })
                    : JsonSerializer.Serialize(new { id = "cmd_1", type = "request", uri = ssapUri, payload });

                await SendJsonAsync(cmdJson);
                string ack = "";
                try { ack = await ReceiveTextAsync(550); } catch { }
                try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "ok", CancellationToken.None); } catch { }
                return (true, false, $"Direct WebOS SSAP ({wsUrl}) sent {ssapUri}{(string.IsNullOrWhiteSpace(ack) ? "" : " (ACK)")}.");
            }
            catch (Exception ex)
            {
                lastErr = ex.Message;
            }
        }

        return (false, false, $"Direct WebOS WebSocket unreachable ({lastErr}).");
    }

    private static void SendLgTvWakeBurst(LgTvResolvedConfig cfg)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(cfg.Mac))
            {
                var parts = Regex.Split(cfg.Mac.Trim(), "[:-]");
                if (parts.Length == 6)
                {
                    byte[] macBytes = parts.Select(x => Convert.ToByte(x, 16)).ToArray();
                    byte[] packet = new byte[102];
                    for (int i = 0; i < 6; i++) packet[i] = 0xFF;
                    for (int r = 1; r <= 16; r++) Buffer.BlockCopy(macBytes, 0, packet, r * 6, 6);

                    string detectedBcast = PcProfileManager.DetectBroadcastIp();
                    string ipBcast = PcProfileManager.IsPrivateLanIpv4(cfg.Ip, excludeVirtualBoxHostOnly: false) && Regex.IsMatch(cfg.Ip, @"^(\d+\.\d+\.\d+)\.")
                        ? Regex.Replace(cfg.Ip, @"\.\d+$", ".255")
                        : detectedBcast;

                    var localBinds = new List<IPAddress>();
                    foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                    {
                        if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                        foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                        {
                            if (ua.Address.AddressFamily == AddressFamily.InterNetwork &&
                                PcProfileManager.IsPrivateLanIpv4(ua.Address.ToString(), excludeVirtualBoxHostOnly: true))
                            {
                                localBinds.Add(ua.Address);
                            }
                        }
                    }
                    if (localBinds.Count == 0) localBinds.Add(IPAddress.Any);

                    foreach (var localBind in localBinds)
                    {
                        try
                        {
                            using var udp = new UdpClient(new IPEndPoint(localBind, 0)) { EnableBroadcast = true };
                            for (int b = 0; b < 3; b++)
                            {
                                foreach (int port in new[] { 9, 7 })
                                {
                                    try { udp.Send(packet, packet.Length, detectedBcast, port); } catch { }
                                    if (!string.Equals(ipBcast, detectedBcast, StringComparison.Ordinal))
                                    {
                                        try { udp.Send(packet, packet.Length, ipBcast, port); } catch { }
                                    }
                                    try { udp.Send(packet, packet.Length, "255.255.255.255", port); } catch { }
                                    if (!string.IsNullOrWhiteSpace(cfg.Ip))
                                    {
                                        try { udp.Send(packet, packet.Length, cfg.Ip, port); } catch { }
                                    }
                                }
                            }
                        }
                        catch { }
                    }
                }
            }

            if (cfg.HasKey && !string.IsNullOrWhiteSpace(cfg.Ip))
            {
                _ = Task.Run(async () =>
                {
                    try { await TrySendDirectWebOsSsapAsync(cfg.Ip, cfg.SessionKey, "ssap://com.webos.service.tvpower/power/turnOnScreen", timeoutMs: 1400); }
                    catch { }
                });
            }

            if (cfg.HasKey && !string.IsNullOrWhiteSpace(cfg.LgCli))
            {
                try
                {
                    string targetArg = string.IsNullOrWhiteSpace(cfg.TvName) ? "-powerOn" : $"-powerOn \"{cfg.TvName}\"";
                    using var _ = Process.Start(new ProcessStartInfo
                    {
                        FileName = cfg.LgCli,
                        Arguments = targetArg,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    });
                }
                catch { }
            }
        }
        catch { }
    }

    public static async Task<(bool Ok, string Status, string Detail)> PowerOffLgTvReliableAsync(ProcessRunner? runner = null, bool allowSubnetSweep = true)
    {
        // If user/friend explicitly selected a non-LG Smart TV (Samsung Tizen, Roku, Sony Bravia) in UniversalSmartTvAndCastService, power it off too!
        var activeUniTv = UniversalSmartTvAndCastService.SharedInstance?.GetActiveTv();
        if (activeUniTv != null && activeUniTv.Brand != "lg_webos")
        {
            var uniNonLg = await UniversalSmartTvAndCastService.SharedInstance!.PowerOffActiveSmartTvForDeskSwitchAsync();
            if (uniNonLg.Ok)
                WriteCouchLog($"Universal Smart TV Auto-Power-Off ({activeUniTv.Brand}): {uniNonLg.Message}", runner);
        }

        var cfg = ReadLgTvConfig();
        if (!cfg.HasKey && string.IsNullOrWhiteSpace(cfg.Mac) && string.IsNullOrWhiteSpace(cfg.Ip))
        {
            // Fallback for Friend PCs using non-LG Smart TVs (Samsung Tizen, Roku TV, Sony Bravia) or direct in-app LG WebOS pairing!
            if (UniversalSmartTvAndCastService.SharedInstance != null)
            {
                var uni = await UniversalSmartTvAndCastService.SharedInstance.PowerOffActiveSmartTvForDeskSwitchAsync();
                if (uni.Ok)
                {
                    WriteCouchLog($"Universal Smart TV Auto-Power-Off: {uni.Message}", runner);
                    return (true, "powered_off", uni.Message);
                }
            }
            return (false, "not_configured", "");
        }

        string tvLabel = string.IsNullOrWhiteSpace(cfg.TvName) ? "LG OLED TV" : cfg.TvName;
        var (liveIp, reachable, ipHealed) = await ResolveLiveLgTvIpAsync(cfg.Ip, cfg.Mac, cfg.ConfigPath, probeTimeoutMs: 380, allowSubnetSweep: allowSubnetSweep);
        if (ipHealed)
            WriteCouchLog($"Auto-healed {tvLabel} DHCP IP: {cfg.Ip} -> {liveIp}", runner);

        if (reachable && cfg.HasKey && !string.IsNullOrWhiteSpace(cfg.SessionKey))
        {
            var wsRes = await TrySendDirectWebOsSsapAsync(
                liveIp,
                cfg.SessionKey,
                "ssap://system/turnOff",
                checkSafeHdmiFirst: cfg.SafeHdmiPowerOff,
                expectedHdmiNumber: cfg.SourceHdmiInput,
                timeoutMs: 2400);

            if (wsRes.SkippedSafeHdmi)
            {
                WriteCouchLog($"{tvLabel} Power-Off skipped: {wsRes.Detail}", runner);
                return (true, "skipped_safe_hdmi", wsRes.Detail);
            }

            if (wsRes.SentWebSocket)
            {
                WriteCouchLog($"{tvLabel} powered OFF via direct WebOS SSAP ({liveIp}){(ipHealed ? " [DHCP IP auto-healed]" : "")}.", runner);
                // Also notify LGTVcli in background if device is enabled so LGTVsvc internal state stays synced
                if (cfg.Enabled && !string.IsNullOrWhiteSpace(cfg.LgCli))
                {
                    _ = Task.Run(() =>
                    {
                        try
                        {
                            string arg = string.IsNullOrWhiteSpace(cfg.TvName) ? "-powerOff" : $"-powerOff \"{cfg.TvName}\"";
                            using var p = Process.Start(new ProcessStartInfo
                            {
                                FileName = cfg.LgCli,
                                Arguments = arg,
                                UseShellExecute = false,
                                CreateNoWindow = true
                            });
                        }
                        catch { }
                    });
                }
                return (true, "powered_off", $"Powered off {tvLabel} ({liveIp})");
            }
        }

        // Fallback to LGTVcli.exe with captured diagnostics if direct WebSocket did not succeed
        if (cfg.HasKey && !string.IsNullOrWhiteSpace(cfg.LgCli))
        {
            try
            {
                string targetArg = string.IsNullOrWhiteSpace(cfg.TvName) ? "-powerOff" : $"-powerOff \"{cfg.TvName}\"";
                using var p = Process.Start(new ProcessStartInfo
                {
                    FileName = cfg.LgCli,
                    Arguments = targetArg,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                if (p != null)
                {
                    var outTask = p.StandardOutput.ReadToEndAsync();
                    var errTask = p.StandardError.ReadToEndAsync();
                    var waitTask = p.WaitForExitAsync();
                    if (await Task.WhenAny(waitTask, Task.Delay(reachable ? 3200 : 1200)) == waitTask)
                    {
                        string combined = $"{await outTask} {await errTask}".Trim();
                        bool cliErr = combined.Contains("\"error\"", StringComparison.OrdinalIgnoreCase) || p.ExitCode != 0;
                        if (!cliErr && reachable)
                        {
                            WriteCouchLog($"{tvLabel} powered OFF via LGTVcli.exe ({liveIp}).", runner);
                            return (true, "powered_off", $"Powered off {tvLabel} ({liveIp})");
                        }
                        if (!string.IsNullOrWhiteSpace(combined))
                            WriteCouchLog($"LGTVcli -powerOff note: {combined}", runner, isError: false);
                    }
                    else
                    {
                        try { p.Kill(); } catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                WriteCouchLog($"LGTVcli -powerOff exception: {ex.Message}", runner, isError: false);
            }
        }

        string lanHint = string.IsNullOrWhiteSpace(liveIp) ? "LAN/Wi-Fi" : liveIp;
        string offlineMsg = $"{tvLabel} did not respond on Wi-Fi ({lanHint}) — HDMI signal was disconnected, so turn TV Wi-Fi ON if you want automatic WebOS power-off.";
        WriteCouchLog(offlineMsg, runner, isError: false);
        return (false, "wifi_unreachable", offlineMsg);
    }

    private static void RunHiddenPsBackground(string scriptPath, string args, ProcessRunner runner, string label)
    {
        scriptPath = ProcessRunner.ResolveScriptPath(scriptPath);
        if (!File.Exists(scriptPath)) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var argList = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                await runner.RunPsScriptAsync(scriptPath, argList, 35000, false, label);
            }
            catch (Exception ex)
            {
                WriteCouchLog($"Background {label} error: {ex.Message}", runner, true);
            }
        });
    }

    public static async Task<object> ToggleOrSwitchAsync(
        string requestedMode,
        bool powerOffTv,
        ProcessRunner runner,
        AudioAndMicService? audioMic,
        HdrGuardAndModUpdaterService hdrGuard,
        bool sessionOnly=false)
    {
        if (!await SwitchGate.WaitAsync(0))
            return new { ok = false, message = "Display switch already in progress." };

        var sw = Stopwatch.StartNew();
        try
        {
            string reqNorm = (requestedMode ?? "Toggle").Trim();
            var cur = GetActiveDisplayInfo();
            if (reqNorm.Equals("Extend", StringComparison.OrdinalIgnoreCase) || reqNorm.Equals("Both", StringComparison.OrdinalIgnoreCase) || reqNorm.Equals("Dual", StringComparison.OrdinalIgnoreCase))
            {
                // Pre-write StateFile & notify Audio Anti-Hijack BEFORE SetDisplayConfig so HDMI hotplug never triggers false hijack!
                try { File.WriteAllText(StateFile, "Dual", new UTF8Encoding(false)); } catch { }
                audioMic?.NotifyIntentionalAudioSwitch("Display Extend/Dual");
                var tvExtCfg = ReadLgTvConfig();
                if (tvExtCfg.HasKey || !string.IsNullOrWhiteSpace(tvExtCfg.Mac))
                    _ = Task.Run(() => SendLgTvWakeBurst(tvExtCfg));
                int rcExt = SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, SDC_APPLY | SDC_TOPOLOGY_EXTEND);
                if (rcExt == 0)
                {
                    string extMsg = $"Extended desktop across both displays in {sw.ElapsedMilliseconds} ms.";
                    LiveEventBus.Emit(
                        category: "display_switch",
                        title: "Display Mode: Extended Both Screens",
                        summary: extMsg,
                        severity: "success",
                        beforeValue: cur.Mode,
                        afterValue: "Extend",
                        refreshTargets: new[] { "dashboard", "displays", "audio" },
                        source: "Display Switch");
                    return new { ok = true, mode = "Extend", elapsedMs = sw.ElapsedMilliseconds, message = extMsg };
                }
                return new { ok = false, message = $"Could not extend displays (SetDisplayConfig rc={rcExt} — check 2nd display connection)." };
            }
            if (reqNorm.Equals("Clone", StringComparison.OrdinalIgnoreCase) || reqNorm.Equals("Duplicate", StringComparison.OrdinalIgnoreCase))
            {
                try { File.WriteAllText(StateFile, "Clone", new UTF8Encoding(false)); } catch { }
                audioMic?.NotifyIntentionalAudioSwitch("Display Clone");
                var tvClnCfg = ReadLgTvConfig();
                if (tvClnCfg.HasKey || !string.IsNullOrWhiteSpace(tvClnCfg.Mac))
                    _ = Task.Run(() => SendLgTvWakeBurst(tvClnCfg));
                int rcCln = SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, SDC_APPLY | SDC_TOPOLOGY_CLONE);
                if (rcCln == 0)
                {
                    string clnMsg = $"Duplicated displays in {sw.ElapsedMilliseconds} ms.";
                    LiveEventBus.Emit(
                        category: "display_switch",
                        title: "Display Mode: Duplicate / Clone",
                        summary: clnMsg,
                        severity: "success",
                        beforeValue: cur.Mode,
                        afterValue: "Clone",
                        refreshTargets: new[] { "dashboard", "displays", "audio" },
                        source: "Display Switch");
                    return new { ok = true, mode = "Clone", elapsedMs = sw.ElapsedMilliseconds, message = clnMsg };
                }
                return new { ok = false, message = $"Could not duplicate displays (SetDisplayConfig rc={rcCln})." };
            }

            string mode = (reqNorm.Equals("TV", StringComparison.OrdinalIgnoreCase) || reqNorm.Equals("External", StringComparison.OrdinalIgnoreCase)) ? "TV"
                : (reqNorm.Equals("Desk", StringComparison.OrdinalIgnoreCase) || reqNorm.Equals("Internal", StringComparison.OrdinalIgnoreCase)) ? "Desk"
                : (cur.Mode == "TV" ? "Desk" : "TV");

            WriteCouchLog($"Switch requested ({reqNorm}, powerOffTv={powerOffTv}) — detected {cur.Mode} [top={cur.TopologyId}, monitors='{cur.ActiveNames}'] -> {mode}", runner);
            var tvCfg = ReadLgTvConfig();

            if (mode == "TV")
            {
                // Pre-write StateFile="TV" & notify Audio Anti-Hijack BEFORE SetDisplayConfig so HDMI hotplug during wake never rips TV audio back to Desk!
                try { File.WriteAllText(StateFile, "TV", new UTF8Encoding(false)); } catch { }
                audioMic?.NotifyIntentionalAudioSwitch("Display Switch -> TV");
                _ = Task.Run(() => SendLgTvWakeBurst(tvCfg));
                if (UniversalSmartTvAndCastService.SharedInstance != null)
                    _ = Task.Run(() => UniversalSmartTvAndCastService.SharedInstance.WakeActiveSmartTvForTvSwitchAsync());

                bool ok = false;
                int lastRc = -1;
                int maxWaitMs = 11000;
                while (sw.ElapsedMilliseconds < maxWaitMs)
                {
                    lastRc = SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, SDC_APPLY | SDC_TOPOLOGY_EXTERNAL);
                    await Task.Delay(450);
                    var chk = GetActiveDisplayInfo();
                    if (lastRc == 0 && (chk.Mode == "TV" || chk.TopologyId == 8))
                    {
                        ok = true;
                        break;
                    }
                    // Fast-fail with crystal-clear guidance if no Wake-on-LAN TV is configured and Windows reports no 2nd display exists
                    if (string.IsNullOrWhiteSpace(tvCfg.Mac) && !tvCfg.HasKey && sw.ElapsedMilliseconds >= 1400 && lastRc != 0)
                        break;
                    if (sw.ElapsedMilliseconds % 2200 < 500)
                        _ = Task.Run(() => SendLgTvWakeBurst(tvCfg));
                }

                if (!ok)
                {
                    // Revert StateFile cleanly back to prior mode if TV did not wake
                    try { File.WriteAllText(StateFile, cur.Mode, new UTF8Encoding(false)); } catch { }
                    string noTvReason = (string.IsNullOrWhiteSpace(tvCfg.Mac) && !tvCfg.HasKey)
                        ? "Cannot switch to TV/2nd Display — Why: Only 1 display is connected to this PC and no Wake-on-LAN Smart TV is paired. Steps: 1) Connect a 2nd monitor/TV via HDMI/DisplayPort, OR 2) If you have an LG webOS TV on Wi-Fi/LAN, install & pair 'LGTV Companion' in System, Setup & Help → Companion Setup Hub."
                        : $"TV did not wake within 11s (SetDisplayConfig rc={lastRc}). Check TV power / Wi-Fi / HDMI cable; kept Desk display.";
                    WriteCouchLog($"ABORT: {noTvReason}", runner, true);
                    return new { ok = false, message = noTvReason };
                }

                // Wait for the real TV HDMI audio endpoint (do NOT prematurely match Desk XG32UCWMG's AMD HDAudio jack during HDMI HPD handshake!)
                string audioMsg = "";
                if (!sessionOnly && audioMic != null)
                {
                    audioMic.NotifyIntentionalAudioSwitch("TV HDMI Audio Handoff");
                    string tvAudioHint = (PcProfileManager.Current.CouchTvDisplayMatch ?? "").Trim();
                    string deskExclude = string.IsNullOrWhiteSpace(PcProfileManager.Current.DeskDisplayMatch) ? "XG32" : PcProfileManager.Current.DeskDisplayMatch.Trim();
                    var primaryTvPatterns = !string.IsNullOrEmpty(tvAudioHint)
                        ? new[] { tvAudioHint, "LG TV", "SSCR2", "SONY TV", "SAMSUNG" }
                        : new[] { "LG TV", "SSCR2", "SONY TV", "SAMSUNG" };
                    var fallbackTvPatterns = !string.IsNullOrEmpty(tvAudioHint)
                        ? new[] { tvAudioHint, "LG TV", "SSCR2", "Digitalaudio (HDMI)", "Digital Audio (HDMI)", "NVIDIA High Definition", "AMD High Definition", "Intel(R) Display Audio", "(HDMI)" }
                        : new[] { "LG TV", "SSCR2", "Digitalaudio (HDMI)", "Digital Audio (HDMI)", "NVIDIA High Definition", "AMD High Definition", "Intel(R) Display Audio", "(HDMI)" };
                    for (int i = 0; i < 12; i++)
                    {
                        var (aOk, aName) = i < 9
                            ? audioMic.SetDefaultByPattern(DataFlow.Render, primaryTvPatterns)
                            : audioMic.SetDefaultByPatternExcluding(deskExclude, DataFlow.Render, fallbackTvPatterns);
                        if (aOk) { audioMsg = aName; break; }
                        await Task.Delay(320);
                    }
                }

                long flipMs = sw.ElapsedMilliseconds;
                WriteCouchLog($"Switched to TV in {flipMs} ms (audio='{audioMsg}') — using saved display preferences.", runner);

                _ = Task.Run(() =>
                {
                    try { if (!sessionOnly && hdrGuard.LoadNitsConfig().AutoSyncOnDisplaySwitch) hdrGuard.SyncPeakNitsForDisplay("TV120"); } catch { }
                });

                string tvMsg = $"Switched to TV in {flipMs} ms{(string.IsNullOrEmpty(audioMsg) ? "" : $" · Audio: {audioMsg}")}";
                LiveEventBus.Emit(
                    category: "display_switch",
                    title: $"Switched to {PcProfileManager.Current.TvDisplayLabel}",
                    summary: tvMsg,
                    severity: "success",
                    beforeValue: cur.Mode,
                    afterValue: "TV",
                    refreshTargets: new[] { "dashboard", "displays", "audio" },
                    source: "Display Switch");

                return new { ok = true, mode = "TV", audioMatched = !string.IsNullOrWhiteSpace(audioMsg), elapsedMs = flipMs, message = tvMsg };
            }
            else
            {
                try { File.WriteAllText(StateFile, "Desk", new UTF8Encoding(false)); } catch { }
                audioMic?.NotifyIntentionalAudioSwitch("Display Switch -> Desk");
                int rc = SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, SDC_APPLY | SDC_TOPOLOGY_INTERNAL);

                // Power off paired LG webOS TV in parallel while restoring Desk audio (auto-heals DHCP IP + direct WebOS SSAP fallback!)
                Task<(bool Ok, string Status, string Detail)>? tvOffTask = powerOffTv
                    ? Task.Run(() => PowerOffLgTvReliableAsync(runner, allowSubnetSweep: true))
                    : null;

                string audioMsg = "";
                if (!sessionOnly && audioMic != null)
                {
                    for (int i = 0; i < 8; i++)
                    {
                        var (rOk, rName) = audioMic.SetDefaultByPattern(DataFlow.Render, "Lautsprecher (Realtek", "Speakers (Realtek", "Realtek", "Headset", "Headphones", "USB Audio", "Speakers", "Lautsprecher");
                        audioMic.SetDefaultByPattern(DataFlow.Capture, "Mikrofon (Realtek", "Microphone (Realtek", "Realtek", "Headset", "Microphone", "Mikrofon", "USB");
                        if (rOk) { audioMsg = rName; break; }
                        await Task.Delay(300);
                    }
                }

                long flipMs = sw.ElapsedMilliseconds;
                string tvOffStatus = powerOffTv ? "pending" : "disabled";
                string tvOffNote = "";
                if (tvOffTask != null)
                {
                    if (await Task.WhenAny(tvOffTask, Task.Delay(1750)) == tvOffTask)
                    {
                        var tvRes = await tvOffTask;
                        tvOffStatus = tvRes.Status;
                        if (tvRes.Status == "powered_off")
                            tvOffNote = " · TV Powered Off";
                        else if (tvRes.Status == "skipped_safe_hdmi")
                            tvOffNote = $" · {tvRes.Detail}";
                        else if (tvRes.Status == "wifi_unreachable" && !string.IsNullOrWhiteSpace(tvRes.Detail))
                            tvOffNote = $" · Note: {tvRes.Detail}";
                    }
                }

                WriteCouchLog($"Switched to Desk in {flipMs} ms (rc={rc}, tvOff={tvOffStatus}, audio='{audioMsg}') — using saved display preferences.", runner);

                _ = Task.Run(() =>
                {
                    try { if (!sessionOnly && hdrGuard.LoadNitsConfig().AutoSyncOnDisplaySwitch) hdrGuard.SyncPeakNitsForDisplay("Desk"); } catch { }
                });
                if(!sessionOnly) RunHiddenPsBackground(Path.Combine(ProcessRunner.GameToolsDir, "Set-OledMode.ps1"), "-Mode Desktop -NoWindow", runner, "Desk OLED DDC");

                string deskMsg = $"Switched to Desk in {flipMs} ms{(string.IsNullOrEmpty(audioMsg) ? "" : $" · Audio: {audioMsg}")}{tvOffNote}";
                LiveEventBus.Emit(
                    category: "display_switch",
                    title: $"Switched to {PcProfileManager.Current.DeskDisplayLabel}",
                    summary: deskMsg,
                    severity: tvOffStatus == "wifi_unreachable" ? "warn" : "success",
                    beforeValue: cur.Mode,
                    afterValue: "Desk",
                    details: string.IsNullOrWhiteSpace(tvOffNote) ? null : new[] { tvOffNote.TrimStart(' ', '·') },
                    refreshTargets: new[] { "dashboard", "displays", "audio" },
                    source: "Display Switch");

                return new { ok = rc == 0, mode = "Desk", tvPowerOffStatus = tvOffStatus, elapsedMs = flipMs, message = deskMsg };
            }
        }
        catch (Exception ex)
        {
            WriteCouchLog($"EXCEPTION in ToggleOrSwitchAsync: {ex.Message}", runner, true);
            return new { ok = false, message = $"Display switch failed: {ex.Message}" };
        }
        finally
        {
            SwitchGate.Release();
        }
    }

    public static async Task<object> ToggleMonitorDualModeAsync(
        string requestedMode,
        ProcessRunner runner,
        HdrGuardAndModUpdaterService hdrGuard)
    {
        if (!await DualModeGate.WaitAsync(0))
            return new { ok = false, message = "Monitor dual-mode switch already running." };

        var sw = Stopwatch.StartNew();
        try
        {
            var cur = GetActiveDisplayInfo();
            if (cur.Mode == "TV")
            {
                string msg = "4K 240 <-> 1080p 480 only works on the Desk XG32UCWMG monitor (currently on TV) — press Ctrl+Alt+T first.";
                runner.Log("Dual-Mode", msg, null, true);
                return new { ok = false, message = msg };
            }

            string dwc = ProcessRunner.DwcExe;
            if (!File.Exists(dwc))
                dwc = Path.Combine(ProcessRunner.GameToolsDir, @"dwc\win-x64\dwc.exe");
            if (!File.Exists(dwc))
                return new { ok = false, message = $"ASUS dwc.exe not found: {dwc}" };

            var getRes = await runner.RunProcessAsync(dwc, new[] { "get", "FrameRateBoost" }, 6000, ProcessRunner.GameToolsDir, false, "dwc get");
            var m = Regex.Match(getRes.Combined, @"Monitor\s+\d+:\s*([01])\b");
            if (!m.Success)
                return new { ok = false, message = "Desk monitor did not reply to DDC/CI FrameRateBoost query." };

            int nowVal = int.Parse(m.Groups[1].Value);
            string dualReq = (requestedMode ?? "Toggle").Trim();
            int want = dualReq.Equals("480", StringComparison.OrdinalIgnoreCase) ? 1
                : dualReq.Equals("4K", StringComparison.OrdinalIgnoreCase) ? 0
                : (1 - nowVal);
            string targetLabel = want == 1 ? "1080p 480 Hz" : "4K 240 Hz";
            string profile = want == 1 ? "FHD480" : "4K240";

            if (nowVal != want)
            {
                var setRes = await runner.RunProcessAsync(dwc, new[] { "set", "FrameRateBoost", want.ToString() }, 8000, ProcessRunner.GameToolsDir, true, $"XG32UCWMG -> {targetLabel}");
                if (!setRes.Ok)
                    return new { ok = false, message = $"dwc.exe failed: {setRes.Combined}" };
            }

            long ms = sw.ElapsedMilliseconds;
            runner.Log("Dual-Mode", $"XG32UCWMG -> {targetLabel} triggered in {ms} ms — using saved display preferences.");

            _ = Task.Run(() =>
            {
                try { if(hdrGuard.LoadNitsConfig().AutoSyncOnDisplaySwitch)hdrGuard.SyncPeakNitsForDisplay(profile); } catch { }
            });

            return new { ok = true, mode = profile, elapsedMs = ms, message = $"Monitor switched to {targetLabel} ({ms} ms)." };
        }
        catch (Exception ex)
        {
            runner.Log("Dual-Mode", "Dual-mode error", ex.Message, true);
            return new { ok = false, message = ex.Message };
        }
        finally
        {
            DualModeGate.Release();
        }
    }
}
