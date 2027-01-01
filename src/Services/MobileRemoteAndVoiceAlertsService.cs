using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace UltimateControlCenter.Services;

#region Mobile Remote, Voice Copilot & Away Alerts Models

public sealed class MobileRemoteAndVoiceConfig
{
    // Mobile Couch Remote PWA (ASUS ROG Phone 6 / Any Phone on Wi-Fi or Tailscale)
    public bool RemoteEnabled { get; set; }
    public bool RemoteChosen { get; set; }
    public string RemotePin { get; set; } = RandomNumberGenerator.GetInt32(100000, 999999).ToString();
    public bool RequirePin { get; set; } = true;
    public int TelemetryRefreshMs { get; set; } = 1500;

    // Hands-Free Couch Voice Copilot
    public bool VoiceEnabled { get; set; } = true;
    public string VoiceLanguage { get; set; } = "auto"; // auto | tr | de | en | fr | es | ru
    public string SttMode { get; set; } = "auto"; // auto | whisper_cpp | windows_speech | browser_web_speech
    public string TtsMode { get; set; } = "neural_auto"; // neural_auto | windows_sapi | toast_only | silent
    public int TtsVolumePct { get; set; } = 85;
    public int TtsRate { get; set; } = 1; // -5..5
    public bool SpeakReplies { get; set; } = true;
    public bool AutoStopMicOnSilence { get; set; } = true;
    public bool AutoSendVoiceInAiChat { get; set; } = true;
    public bool AutoSpeakAiChatReplies { get; set; } = true;
    public bool RouteUnknownToAiCopilot { get; set; } = true;
    public string WakeChordHint { get; set; } = "LB + RB + Back (or Mobile Mic)";
    public string VoiceHotkey { get; set; } = "Ctrl+Alt+V";
    public int LocalMicCaptureSeconds { get; set; } = 5;

    // Away-From-PC Rig Alerts (with 100% local offline toast/chime fallback!)
    public bool AlertsEnabled { get; set; } = true;
    public bool LocalToastFallback { get; set; } = true;
    public int AlertCooldownSec { get; set; } = 120;
    public bool DiscordWebhookEnabled { get; set; } = false;
    public string DiscordWebhookUrl { get; set; } = "";
    public bool TwilioEnabled { get; set; } = false;
    public string TwilioAccountSid { get; set; } = "";
    public string TwilioAuthToken { get; set; } = "";
    public string TwilioFromNumber { get; set; } = "";
    public string TwilioToNumber { get; set; } = "";
    public bool AlertOnDownloadComplete { get; set; } = true;
    public bool AlertOnGameUpdateComplete { get; set; } = true;
    public bool AlertOnThermalSpike { get; set; } = true;
    public int ThermalThresholdC { get; set; } = 92;
    public bool AlertOnWatchPartyInvite { get; set; } = true;
}

public sealed record AlertHistoryEntry(
    string Id,
    string Timestamp,
    string Category,
    string Title,
    string Message,
    List<string> DeliveredChannels,
    List<string> FailedChannels
);

public sealed record VoiceCommandResult(
    bool Ok,
    string Transcript,
    string Route,      // deterministic | ai_copilot | fallback
    string ActionTaken,
    string ReplyText,
    bool SpokeAloud,
    string? ServiceDetail = null
);

#endregion

/// <summary>
/// v10.14 Mobile Couch Remote &amp; Live Second-Screen Telemetry Deck (PWA for ROG Phone 6 / any phone),
/// Hands-Free Couch Voice Copilot (Local whisper.cpp / Browser Speech / Offline Windows SAPI TTS),
/// and Away-From-PC Rig Alerts (Discord Webhook + Optional Twilio SMS + Always-On Local Offline Fallback).
/// </summary>
public sealed class MobileRemoteAndVoiceAlertsService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(10)
    })
    { Timeout = TimeSpan.FromSeconds(12) };

    private static readonly HttpClient WarmWhisperHttp = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(10)
    })
    { Timeout = TimeSpan.FromSeconds(35) };

    private const int WarmWhisperPort = 18179;
    private static readonly SemaphoreSlim WarmWhisperGate = new(1, 1);
    private static readonly Lock WarmWhisperLock = new();
    private static Process? _warmWhisperProc;
    private static string _warmWhisperLoadedModel = "";
    private static DateTime _lastWarmWhisperUseUtc = DateTime.MinValue;
    private static CancellationTokenSource? _warmWhisperIdleCts;
    private static readonly IntPtr WarmWhisperKillJob = CreateWarmWhisperKillJob();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll")]
    private static extern bool SetInformationJobObject(IntPtr hJob, int infoType, ref WhisperJobExtendedLimitInfo lpJobObjectInfo, uint cbJobObjectInfoLength);

    [DllImport("kernel32.dll")]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [StructLayout(LayoutKind.Sequential)]
    private struct WhisperJobBasicLimitInfo
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WhisperJobIoCounters
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WhisperJobExtendedLimitInfo
    {
        public WhisperJobBasicLimitInfo BasicLimitInformation;
        public WhisperJobIoCounters IoInfo;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    private static IntPtr CreateWarmWhisperKillJob()
    {
        try
        {
            IntPtr h = CreateJobObject(IntPtr.Zero, null);
            if (h == IntPtr.Zero) return IntPtr.Zero;
            var info = new WhisperJobExtendedLimitInfo();
            info.BasicLimitInformation.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            SetInformationJobObject(h, 9, ref info, (uint)Marshal.SizeOf<WhisperJobExtendedLimitInfo>());
            return h;
        }
        catch { return IntPtr.Zero; }
    }

    private static readonly HttpClient WhisperDlHttp = CreateWhisperDownloadHttpClient();

    private static HttpClient CreateWhisperDownloadHttpClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        })
        {
            Timeout = TimeSpan.FromMinutes(10)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(AppVersionInfo.BrowserUserAgent);
        return client;
    }

    private readonly ProcessRunner _runner;
    private readonly string _cfgPath;
    private readonly Lock _lock = new();
    private MobileRemoteAndVoiceConfig _cfg;
    private readonly ConcurrentQueue<AlertHistoryEntry> _alertHistory = new();
    private readonly ConcurrentQueue<VoiceCommandResult> _voiceHistory = new();
    private readonly ConcurrentDictionary<string, DateTime> _lastAlertUtcByCategory = new(StringComparer.OrdinalIgnoreCase);

    private HardwareAndTvService? _hwTv;
    private AudioAndMicService? _audioMic;
    private GameMetricsOverlayService? _overlay;
    private OccasionsAndEncyclopediaService? _occasions;
    private HdrGuardAndModUpdaterService? _hdrGuard;
    private SteamParityService? _steamParity;
    private HydraParityService? _hydraParity;
    private AiAssistantService? _aiAssistant;
    private CompanionSetupService? _companionSetup;
    private AchievementPopupOverlayService? _achPopups;
    private CloudPartyAndSyncService? _cloudParty;
    private Wave5CloudPerksAndEcosystemService? _wave5Perks;
    private PcPilotService? _pcPilot;
    private int _localPort;
    private int _p2pLanPort = 47890;

    public MobileRemoteAndVoiceAlertsService(ProcessRunner runner)
    {
        _runner = runner;
        string ccDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter");
        Directory.CreateDirectory(ccDir);
        _cfgPath = Path.Combine(ccDir, "mobile-remote-voice-alerts.json");
        _cfg = LoadConfig();
    }

    public void AttachCloudParty(CloudPartyAndSyncService cloudParty) => _cloudParty = cloudParty;
    public void AttachWave5Perks(Wave5CloudPerksAndEcosystemService wave5Perks) => _wave5Perks = wave5Perks;
    public void AttachPcPilot(PcPilotService pilot) => _pcPilot = pilot;

    private static readonly Regex PilotActionIntentRx = new(
        @"(?i)(\b(click|install|fill\s+(?:the|this|out|in)|organize|find\s+mod|send\s+message|message\s+my|move\s+files|launch\s+(?:steam|discord|obs|chrome|edge|firefox|game)|start\s+recording|run\s+qa|check\s+ui|patch\s+config)\b|^(?:please\s+)?(?:open|apply\s+to|download|launch)\b|(?<!\p{L})(aç|tıkla|yükle|başvur|düzenle|indir|mesaj\s+at|öffne|klicke|installiere|bewerbe|starte|organisiere)(?!\p{L}))",
        RegexOptions.Compiled);

    private static readonly Regex CasualQuestionPrefixRx = new(
        @"(?i)^(which|what|who|when|where|why|how|does|do\s+you|is\s+this|are\s+there|should\s+i)\b",
        RegexOptions.Compiled);

    internal static string ClassifyVoiceIntent(string transcript, bool pilotEnabled, bool isFullscreenGame)
    {
        if (!pilotEnabled || string.IsNullOrWhiteSpace(transcript))
            return "ai_chat";
        string text = transcript.Trim();
        if (CasualQuestionPrefixRx.IsMatch(text))
            return "ai_chat";
        if (!PilotActionIntentRx.IsMatch(text))
            return "ai_chat";
        return isFullscreenGame ? "pilot_blocked_gaming" : "pilot_mission";
    }

    public void AttachServices(
        HardwareAndTvService hwTv,
        AudioAndMicService audioMic,
        GameMetricsOverlayService overlay,
        OccasionsAndEncyclopediaService occasions,
        HdrGuardAndModUpdaterService hdrGuard,
        SteamParityService steamParity,
        HydraParityService hydraParity,
        AiAssistantService aiAssistant,
        CompanionSetupService companionSetup,
        AchievementPopupOverlayService achPopups,
        int localPort,
        int p2pLanPort)
    {
        _hwTv = hwTv;
        _audioMic = audioMic;
        _overlay = overlay;
        _occasions = occasions;
        _hdrGuard = hdrGuard;
        _steamParity = steamParity;
        _hydraParity = hydraParity;
        _aiAssistant = aiAssistant;
        _companionSetup = companionSetup;
        _achPopups = achPopups;
        _localPort = localPort;
        _p2pLanPort = p2pLanPort > 0 ? p2pLanPort : 47890;
    }

    private MobileRemoteAndVoiceConfig LoadConfig()
    {
        try
        {
            if (File.Exists(_cfgPath))
            {
                var loaded = JsonSerializer.Deserialize<MobileRemoteAndVoiceConfig>(File.ReadAllText(_cfgPath), JsonOpts);
                if (loaded != null)
                {
                    if (!loaded.RemoteChosen) loaded.RemoteEnabled=false;
                    if (string.IsNullOrWhiteSpace(loaded.RemotePin) || loaded.RemotePin.Length < 4)
                        loaded.RemotePin = RandomNumberGenerator.GetInt32(100000, 999999).ToString();
                    return loaded;
                }
            }
        }
        catch { }
        var fresh = new MobileRemoteAndVoiceConfig();
        SaveConfig(fresh);
        return fresh;
    }

    private void SaveConfig(MobileRemoteAndVoiceConfig? cfg = null)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_cfgPath)!);
            string tmp = _cfgPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(cfg ?? _cfg, JsonOpts), new UTF8Encoding(false));
            File.Move(tmp, _cfgPath, overwrite: true);
        }
        catch { }
    }

    public bool ValidateRemotePin(string? supplied)
    {
        MobileRemoteAndVoiceConfig cfg;
        lock (_lock) cfg = _cfg;
        if (!cfg.RemoteEnabled) return false;
        if (!cfg.RequirePin) return true;
        if (string.IsNullOrWhiteSpace(supplied)) return false;
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(supplied.Trim()),
            Encoding.UTF8.GetBytes(cfg.RemotePin.Trim()));
    }

    public bool IsRemoteEnabled() { lock (_lock) return _cfg.RemoteEnabled; }

    public static (string lanIp, string tailscaleIp) DetectLocalRemoteIps()
    {
        string lan = "", ts = "";
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    byte[] b = ua.Address.GetAddressBytes();
                    string ip = ua.Address.ToString();
                    if (b[0] == 100 && b[1] >= 64 && b[1] <= 127 && string.IsNullOrEmpty(ts)) ts = ip;
                    else if ((b[0] == 192 && b[1] == 168) || b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31))
                    {
                        if (string.IsNullOrEmpty(lan) && !ni.Description.Contains("VirtualBox", StringComparison.OrdinalIgnoreCase))
                            lan = ip;
                    }
                }
            }
        }
        catch { }
        return (lan, ts);
    }

    private FriendsAndPartyService? _friendsParty;
    public void AttachFriendsParty(FriendsAndPartyService friendsParty) => _friendsParty = friendsParty;

    public static string ResolveLiveVoiceHotkeyFromWatchersConfig(string? fallbackHotkey = "Ctrl+Alt+V")
    {
        string fb = string.IsNullOrWhiteSpace(fallbackHotkey) ? "Ctrl+Alt+V" : fallbackHotkey.Trim();
        try
        {
            string[] candidates =
            {
                Path.Combine(ProcessRunner.GameToolsDir, "watchers-config.json"),
                Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "watchers-config.json")
            };
            foreach (var p in candidates)
            {
                string? raw = AtomicJsonStore.ReadTextOrRecoverPrev(p);
                if (string.IsNullOrWhiteSpace(raw)) continue;
                using var doc = JsonDocument.Parse(raw);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) continue;

                JsonElement scArr = default;
                bool foundArr = (root.TryGetProperty("Shortcuts", out scArr) && scArr.ValueKind == JsonValueKind.Array)
                             || (root.TryGetProperty("shortcuts", out scArr) && scArr.ValueKind == JsonValueKind.Array);
                if (!foundArr) continue;

                foreach (var item in scArr.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    string id = item.TryGetProperty("Id", out var id1) ? (id1.GetString() ?? "")
                        : (item.TryGetProperty("id", out var id2) ? (id2.GetString() ?? "") : "");
                    string act = item.TryGetProperty("ActionType", out var ac1) ? (ac1.GetString() ?? "")
                        : (item.TryGetProperty("actionType", out var ac2) ? (ac2.GetString() ?? "") : "");
                    if (id.Equals("voice_copilot", StringComparison.OrdinalIgnoreCase)
                        || act.Equals("voiceCopilot", StringComparison.OrdinalIgnoreCase))
                    {
                        string hk = item.TryGetProperty("Hotkey", out var hk1) ? (hk1.GetString() ?? "")
                            : (item.TryGetProperty("hotkey", out var hk2) ? (hk2.GetString() ?? "") : "");
                        if (!string.IsNullOrWhiteSpace(hk))
                            return hk.Trim();
                    }
                }
            }
        }
        catch { }
        return fb;
    }

    public object GetStatus()
    {
        MobileRemoteAndVoiceConfig cfg;
        lock (_lock) cfg = _cfg;
        string liveVoiceHotkey = ResolveLiveVoiceHotkeyFromWatchersConfig(cfg.VoiceHotkey);
        var (lanIp, tsIp) = DetectLocalRemoteIps();
        bool p2pLive = !PcProfileManager.LocalOnly && _friendsParty?.IsP2pServerRunning == true;
        int livePort = _friendsParty != null && p2pLive ? _friendsParty.ActualBoundP2pPort : 0;
        string pinQ = cfg.RequirePin ? $"?pin={Uri.EscapeDataString(cfg.RemotePin)}" : "";
        // Never emit a dead LAN :47890 QR code when the P2P LAN host isn't actually bound!
        string lanUrl = (cfg.RemoteEnabled && p2pLive && livePort > 0 && !string.IsNullOrEmpty(lanIp)) ? $"http://{lanIp}:{livePort}/remote{pinQ}" : "";
        string tsUrl = (cfg.RemoteEnabled && p2pLive && livePort > 0 && !string.IsNullOrEmpty(tsIp)) ? $"http://{tsIp}:{livePort}/remote{pinQ}" : "";
        string localPreviewUrl = _localPort > 0 ? $"http://127.0.0.1:{_localPort}/remote{pinQ}" : "";
        string qrTarget = !string.IsNullOrEmpty(lanUrl) ? lanUrl : (!string.IsNullOrEmpty(tsUrl) ? tsUrl : localPreviewUrl);
        string qrSvg = !string.IsNullOrEmpty(qrTarget) ? QrSvgGenerator.GenerateSvg(qrTarget, 4) : "";

        string? whisperExePath = ResolveWhisperCliExe();
        string? whisperServerPath = ResolveWhisperServerExe();
        string? whisperModelPath = ResolveWhisperModelPath();
        bool whisperInstalled = (!string.IsNullOrEmpty(whisperExePath) || !string.IsNullOrEmpty(whisperServerPath)) && !string.IsNullOrEmpty(whisperModelPath);

        return new
        {
            ok = true,
            lanIp,
            tailscaleIp = tsIp,
            lanListenerRunning = p2pLive,
            lanBoundPort = livePort,
            lanRemoteUrl = lanUrl,
            tailscaleRemoteUrl = tsUrl,
            localPreviewUrl,
            qrTargetUrl = qrTarget,
            qrSvg,
            whisperInstalled,
            whisperBinaryFound = !string.IsNullOrEmpty(whisperExePath) || !string.IsNullOrEmpty(whisperServerPath),
            whisperServerFound = !string.IsNullOrEmpty(whisperServerPath),
            whisperServerWarm = IsWarmWhisperServerAlive(),
            whisperModelFound = !string.IsNullOrEmpty(whisperModelPath),
            whisperModelName = !string.IsNullOrEmpty(whisperModelPath) ? Path.GetFileName(whisperModelPath) : "",
            whisperInstalling = _whisperInstalling == 1,
            whisperInstallPct = _whisperInstallPct,
            whisperInstallPhase = _whisperInstallPhase,
            isRecordingMic = IsInteractiveMicRecording,
            micLevelPct = _liveMicLevelPct,
            isSpeaking = IsSpeaking,
            voiceHotkey = liveVoiceHotkey,
            config = new
            {
                remoteEnabled = cfg.RemoteEnabled,
                remotePin = cfg.RemotePin,
                requirePin = cfg.RequirePin,
                telemetryRefreshMs = cfg.TelemetryRefreshMs,
                voiceEnabled = cfg.VoiceEnabled,
                voiceLanguage = string.IsNullOrWhiteSpace(cfg.VoiceLanguage) ? "auto" : cfg.VoiceLanguage,
                sttMode = cfg.SttMode,
                ttsMode = cfg.TtsMode,
                ttsVolumePct = cfg.TtsVolumePct,
                ttsRate = cfg.TtsRate,
                speakReplies = cfg.SpeakReplies,
                autoStopMicOnSilence = cfg.AutoStopMicOnSilence,
                autoSendVoiceInAiChat = cfg.AutoSendVoiceInAiChat,
                autoSpeakAiChatReplies = cfg.AutoSpeakAiChatReplies,
                routeUnknownToAiCopilot = cfg.RouteUnknownToAiCopilot,
                wakeChordHint = cfg.WakeChordHint,
                voiceHotkey = liveVoiceHotkey,
                localMicCaptureSeconds = cfg.LocalMicCaptureSeconds,
                alertsEnabled = cfg.AlertsEnabled,
                localToastFallback = cfg.LocalToastFallback,
                alertCooldownSec = cfg.AlertCooldownSec,
                discordWebhookEnabled = cfg.DiscordWebhookEnabled,
                discordWebhookUrl = string.IsNullOrWhiteSpace(cfg.DiscordWebhookUrl) ? "" : "••••••••",
                hasDiscordWebhook = !string.IsNullOrWhiteSpace(cfg.DiscordWebhookUrl),
                twilioEnabled = cfg.TwilioEnabled,
                twilioAccountSid = cfg.TwilioAccountSid,
                twilioAuthToken = string.IsNullOrWhiteSpace(cfg.TwilioAuthToken) ? "" : "••••••••",
                hasTwilioToken = !string.IsNullOrWhiteSpace(cfg.TwilioAuthToken),
                twilioFromNumber = cfg.TwilioFromNumber,
                twilioToNumber = cfg.TwilioToNumber,
                alertOnDownloadComplete = cfg.AlertOnDownloadComplete,
                alertOnGameUpdateComplete = cfg.AlertOnGameUpdateComplete,
                alertOnThermalSpike = cfg.AlertOnThermalSpike,
                thermalThresholdC = cfg.ThermalThresholdC,
                alertOnWatchPartyInvite = cfg.AlertOnWatchPartyInvite
            },
            recentVoiceCommands = _voiceHistory.Reverse().Take(15).ToList(),
            recentAlerts = _alertHistory.Reverse().Take(15).ToList()
        };
    }

    public object UpdateConfig(JsonElement body)
    {
        lock (_lock)
        {
            bool GetBool(string k, bool cur) => body.TryGetProperty(k, out var el) && el.ValueKind is JsonValueKind.True or JsonValueKind.False ? el.GetBoolean() : cur;
            string GetStr(string k, string cur, bool skipMasked = false)
            {
                if (!body.TryGetProperty(k, out var el) || el.ValueKind != JsonValueKind.String) return cur;
                string v = (el.GetString() ?? "").Trim();
                if (skipMasked && v == "••••••••") return cur;
                return v;
            }
            int GetInt(string k, int cur, int min, int max) =>
                body.TryGetProperty(k, out var el) && el.ValueKind == JsonValueKind.Number ? Math.Clamp(el.GetInt32(), min, max) : cur;

            if (GetBool("saveRemote",false))
            {
                _cfg.RemoteEnabled=GetBool("remoteEnabled",_cfg.RemoteEnabled);
                _cfg.RemoteChosen=true;
            }
            _cfg.RequirePin = GetBool("requirePin", _cfg.RequirePin);
            _cfg.TelemetryRefreshMs = GetInt("telemetryRefreshMs", _cfg.TelemetryRefreshMs, 750, 10000);
            if (body.TryGetProperty("rotatePin", out var rp) && rp.ValueKind == JsonValueKind.True)
                _cfg.RemotePin = RandomNumberGenerator.GetInt32(100000, 999999).ToString();
            else
            {
                string pin = GetStr("remotePin", _cfg.RemotePin);
                if (pin.Length is >= 4 and <= 16) _cfg.RemotePin = pin;
            }

            _cfg.VoiceEnabled = GetBool("voiceEnabled", _cfg.VoiceEnabled);
            string vLang = GetStr("voiceLanguage", _cfg.VoiceLanguage).ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(vLang)) _cfg.VoiceLanguage = vLang;
            _cfg.SttMode = GetStr("sttMode", _cfg.SttMode).ToLowerInvariant();
            _cfg.TtsMode = GetStr("ttsMode", _cfg.TtsMode).ToLowerInvariant();
            _cfg.TtsVolumePct = GetInt("ttsVolumePct", _cfg.TtsVolumePct, 0, 100);
            _cfg.TtsRate = GetInt("ttsRate", _cfg.TtsRate, -5, 5);
            _cfg.SpeakReplies = GetBool("speakReplies", _cfg.SpeakReplies);
            _cfg.AutoStopMicOnSilence = GetBool("autoStopMicOnSilence", _cfg.AutoStopMicOnSilence);
            _cfg.AutoSendVoiceInAiChat = GetBool("autoSendVoiceInAiChat", _cfg.AutoSendVoiceInAiChat);
            _cfg.AutoSpeakAiChatReplies = GetBool("autoSpeakAiChatReplies", _cfg.AutoSpeakAiChatReplies);
            _cfg.RouteUnknownToAiCopilot = GetBool("routeUnknownToAiCopilot", _cfg.RouteUnknownToAiCopilot);
            _cfg.WakeChordHint = GetStr("wakeChordHint", _cfg.WakeChordHint);
            _cfg.VoiceHotkey = GetStr("voiceHotkey", _cfg.VoiceHotkey);
            _cfg.LocalMicCaptureSeconds = GetInt("localMicCaptureSeconds", _cfg.LocalMicCaptureSeconds, 2, 12);

            _cfg.AlertsEnabled = GetBool("alertsEnabled", _cfg.AlertsEnabled);
            _cfg.LocalToastFallback = GetBool("localToastFallback", _cfg.LocalToastFallback);
            _cfg.AlertCooldownSec = GetInt("alertCooldownSec", _cfg.AlertCooldownSec, 15, 3600);
            _cfg.DiscordWebhookEnabled = GetBool("discordWebhookEnabled", _cfg.DiscordWebhookEnabled);
            _cfg.DiscordWebhookUrl = GetStr("discordWebhookUrl", _cfg.DiscordWebhookUrl, skipMasked: true);
            _cfg.TwilioEnabled = GetBool("twilioEnabled", _cfg.TwilioEnabled);
            _cfg.TwilioAccountSid = GetStr("twilioAccountSid", _cfg.TwilioAccountSid);
            _cfg.TwilioAuthToken = GetStr("twilioAuthToken", _cfg.TwilioAuthToken, skipMasked: true);
            _cfg.TwilioFromNumber = GetStr("twilioFromNumber", _cfg.TwilioFromNumber);
            _cfg.TwilioToNumber = GetStr("twilioToNumber", _cfg.TwilioToNumber);
            _cfg.AlertOnDownloadComplete = GetBool("alertOnDownloadComplete", _cfg.AlertOnDownloadComplete);
            _cfg.AlertOnGameUpdateComplete = GetBool("alertOnGameUpdateComplete", _cfg.AlertOnGameUpdateComplete);
            _cfg.AlertOnThermalSpike = GetBool("alertOnThermalSpike", _cfg.AlertOnThermalSpike);
            _cfg.ThermalThresholdC = GetInt("thermalThresholdC", _cfg.ThermalThresholdC, 65, 110);
            _cfg.AlertOnWatchPartyInvite = GetBool("alertOnWatchPartyInvite", _cfg.AlertOnWatchPartyInvite);

            SaveConfig();
        }
        // Voice, alerts and phone access never change the sharing listener.
        // Hosting has a single explicit switch in Friends & Party.
        return GetStatus();
    }

    // =========================================================================
    // 1. LIVE TELEMETRY & REMOTE ACTIONS FOR MOBILE PWA (ROG PHONE 6 / ANY PHONE)
    // =========================================================================
    public object GetLiveMobileTelemetrySnapshot()
    {
        var snap = _overlay?.GetLiveSnapshot();
        string gpuProf = _hwTv?.GetCurrentGpuProfile() ?? "Unknown";
        return new
        {
            ok = true,
            machine = Environment.MachineName,
            timestamp = DateTime.Now.ToString("HH:mm:ss"),
            gpuProfile = gpuProf,
            isGameActive = snap?.IsGameActive ?? false,
            activeApp = snap?.ActiveApp ?? "Desktop",
            fps = Math.Round(snap?.LiveFps ?? 0, 1),
            onePctLow = Math.Round(snap?.Low1Fps ?? 0, 1),
            frameTimeMs = Math.Round(snap?.FrameMs ?? 0, 1),
            gpuTempC = Math.Round(snap?.GpuTemp ?? 0, 1),
            gpuHotspotC = Math.Round(snap?.GpuHotSpot ?? 0, 1),
            gpuPowerW = Math.Round(snap?.GpuPower ?? 0, 1),
            gpuUtilPct = Math.Round(snap?.GpuUtil ?? 0, 0),
            vramUsedGb = Math.Round(snap?.VramUsedGb ?? 0, 2),
            cpuUtilPct = Math.Round(snap?.CpuUtil ?? snap?.SysCpuPct ?? 0, 0),
            cpuTempC = Math.Round(snap?.CpuTemp ?? 0, 1),
            ramUsedGb = Math.Round(snap?.SysRamUsedGb ?? 0, 1)
        };
    }

    public async Task<object> ExecuteMobileRemoteActionAsync(string action, string value = "")
    {
        string act = (action ?? "").Trim().ToLowerInvariant();
        string val = (value ?? "").Trim();
        try
        {
            switch (act)
            {
                case "display":
                {
                    string mode = val is "Desk" or "TV" or "Extend" or "Clone" or "Toggle" ? val : "Toggle";
                    if (_audioMic != null && _hdrGuard != null)
                        return await NativeDisplaySwitchHelper.ToggleOrSwitchAsync(mode, PcProfileManager.Current.AutoPowerOffTvOnDeskSwitch, _runner, _audioMic, _hdrGuard);
                    return new { ok = false, message = "Display helper not attached." };
                }
                case "gpu_profile":
                {
                    if (_hwTv == null) return new { ok = false, message = "Hardware service unavailable." };
                    string m = val is "Tuned" or "Quiet" or "Stock" ? val : "Quiet";
                    return await _hwTv.SetGpuProfileAsync(m);
                }
                case "tv_power":
                {
                    if (_hwTv == null) return new { ok = false, message = "TV service unavailable." };
                    string cmd = val.Equals("off", StringComparison.OrdinalIgnoreCase) ? "poweroff" : "poweron";
                    return await _hwTv.SendLgTvCommandAsync(cmd);
                }
                case "mic_mute":
                {
                    if (_audioMic == null) return new { ok = false, message = "Audio service unavailable." };
                    return _audioMic.ToggleDefaultMicMute();
                }
                case "audio_mode":
                {
                    if (_audioMic == null) return new { ok = false, message = "Audio service unavailable." };
                    return await _audioMic.SetAudioMatrixModeAsync(string.IsNullOrEmpty(val) ? "SoloHeadphone1" : val);
                }
                case "overlay_toggle":
                    return _overlay?.ToggleOverlay() ?? new { ok = false, message = "Overlay unavailable." };
                case "screenshot":
                    return _hydraParity?.CaptureGameScreenshot() ?? new { ok = false, message = "Screenshot service unavailable." };
                case "replay_clip":
                {
                    if (_steamParity == null) return new { ok = false, message = "Replay service unavailable." };
                    _steamParity.HandleBookmarkOrReplayHotkey();
                    return new { ok = true, message = "Triggered instant replay bookmark / clip!" };
                }
                case "scene":
                {
                    if (_occasions == null) return new { ok = false, message = "Scenes unavailable." };
                    return await _occasions.ExecuteOccasionAsync(string.IsNullOrEmpty(val) ? "movie_night" : val);
                }
                case "voice":
                    return await ExecuteVoiceCommandAsync(val, speakReply: false);
                default:
                    return new { ok = false, message = $"Unknown remote action: {act}" };
            }
        }
        catch (Exception ex)
        {
            return new { ok = false, message = ex.Message };
        }
    }

    // =========================================================================
    // 2. HANDS-FREE COUCH VOICE COPILOT (TR/DE/EN DETERMINISTIC + AI + MULTILINGUAL TTS)
    // =========================================================================
    internal static (bool Ok,string Reply,string Detail) VoiceReceipt(object? response,string accepted,string denied)
    {
        var result=OccasionsAndEncyclopediaService.StepReceipt(response,accepted,denied);
        return (result.Ok,result.Ok?accepted:denied,result.Message);
    }

    public async Task<VoiceCommandResult> ExecuteVoiceCommandAsync(string transcript, bool? speakReply = null, CancellationToken ct = default)
    {
        MobileRemoteAndVoiceConfig cfg;
        lock (_lock) cfg = _cfg;
        string raw = (transcript ?? "").Trim();
        if (string.IsNullOrWhiteSpace(raw))
            return new VoiceCommandResult(false, "", "deterministic", "none", "No speech recognized.", false);

        bool shouldSpeak = (speakReply ?? cfg.SpeakReplies) && cfg.TtsMode is not ("toast_only" or "silent") && cfg.TtsVolumePct > 0;
        string low = raw.ToLowerInvariant();
        string detectedLang = DetectTextLanguage(raw, cfg.VoiceLanguage);
        string? detail = null;
        string actionTaken = "";
        string reply = "";
        string route = "deterministic";
        bool ok = true;

        string L(string en, string tr, string de) => detectedLang switch { "tr" => tr, "de" => de, _ => en };

        async Task ChangeGpuAsync(string mode)
        {
            var result = _hwTv == null ? null : await _hwTv.SetGpuProfileAsync(mode);
            (ok, reply, detail) = VoiceReceipt(result,
                L("GPU preference saved.", "GPU tercihi kaydedildi.", "GPU-Einstellung gespeichert."),
                L("GPU change unconfirmed.", "GPU değişikliği doğrulanamadı.", "GPU-Änderung nicht bestätigt."));
            actionTaken = ok ? "gpu:" + mode : "none";
        }

        async Task RunSceneAsync(string id, string confirmation)
        {
            var result = _occasions == null ? null : await _occasions.ExecuteOccasionAsync(id);
            (ok, reply, detail) = VoiceReceipt(result, confirmation,
                L("Scene unconfirmed.", "Sahne doğrulanamadı.", "Szene nicht bestätigt."));
            actionTaken = ok ? "scene:" + id : "none";
        }

        try
        {
            if (Regex.IsMatch(low, @"\b(switch to tv|tv only|living room tv|couch display|televizyona geç|tv'ye geç|auf tv umschalten|nur tv)\b"))
            {
                if (_audioMic != null && _hdrGuard != null) await NativeDisplaySwitchHelper.ToggleOrSwitchAsync("TV", PcProfileManager.Current.AutoPowerOffTvOnDeskSwitch, _runner, _audioMic, _hdrGuard);
                actionTaken = "display:TV"; reply = L("Switched display to TV Only.", "Ekran televizyona geçirildi.", "Anzeige auf TV umgeschaltet.");
            }
            else if (Regex.IsMatch(low, @"\b(switch to desk|desk only|monitor only|desk monitor|monitöre geç|masaya geç|auf monitor umschalten|nur monitor)\b"))
            {
                if (_audioMic != null && _hdrGuard != null) await NativeDisplaySwitchHelper.ToggleOrSwitchAsync("Desk", PcProfileManager.Current.AutoPowerOffTvOnDeskSwitch, _runner, _audioMic, _hdrGuard);
                actionTaken = "display:Desk"; reply = L("Switched display to Desk Monitor.", "Ekran masa monitörüne geçirildi.", "Anzeige auf Schreibtisch-Monitor umgeschaltet.");
            }
            else if (Regex.IsMatch(low, @"\b(toggle display|switch display|switch monitor|swap screen|ekran değiştir|anzeige wechseln)\b"))
            {
                if (_audioMic != null && _hdrGuard != null) await NativeDisplaySwitchHelper.ToggleOrSwitchAsync("Toggle", PcProfileManager.Current.AutoPowerOffTvOnDeskSwitch, _runner, _audioMic, _hdrGuard);
                actionTaken = "display:Toggle"; reply = L("Toggled active display.", "Aktif ekran değiştirildi.", "Aktive Anzeige umgeschaltet.");
            }
            else if (Regex.IsMatch(low, @"\b(turn on tv|tv on|wake tv|televizyonu aç|tv aç|tv einschalten)\b"))
            {
                if (_hwTv != null) await _hwTv.SendLgTvCommandAsync("poweron");
                actionTaken = "tv:poweron"; reply = L("Sent power on to your Smart TV.", "Televizyona açılma komutu gönderildi.", "Einschaltbefehl an Smart-TV gesendet.");
            }
            else if (Regex.IsMatch(low, @"\b(turn off tv|tv off|sleep tv|televizyonu kapat|tv kapat|tv ausschalten)\b"))
            {
                if (_hwTv != null) await _hwTv.SendLgTvCommandAsync("poweroff");
                actionTaken = "tv:poweroff"; reply = L("Sent power off command to your Smart TV.", "Televizyon kapatıldı.", "Ausschaltbefehl an Smart-TV gesendet.");
            }
            else if (Regex.IsMatch(low, @"\b(mute mic|unmute mic|toggle mic|mikrofonu kapat|mikrofonu aç|mikrofon stumm)\b"))
            {
                _audioMic?.ToggleDefaultMicMute();
                actionTaken = "audio:toggle_mic"; reply = L("Toggled default microphone mute.", "Mikrofon sesi değiştirildi.", "Mikrofon-Stummschaltung umgeschaltet.");
            }
            else if (Regex.IsMatch(low, @"\b(gpu quiet|quiet mode|silent gpu|low power|sessiz mod|gpu leise)\b"))
            {
                await ChangeGpuAsync("Quiet");
            }
            else if (Regex.IsMatch(low, @"\b(gpu tuned|max oc|performance gpu|turbo gpu|performans modu|gpu leistung)\b"))
            {
                await ChangeGpuAsync("Tuned");
            }
            else if (Regex.IsMatch(low, @"\b(gpu stock|default gpu|varsayılan gpu)\b"))
            {
                await ChangeGpuAsync("Stock");
            }
            else if (Regex.IsMatch(low, @"\b(toggle overlay|show fps|hide fps|performance overlay|fps göster|fps gizle|overlay umschalten)\b"))
            {
                _overlay?.ToggleOverlay();
                actionTaken = "overlay:toggle"; reply = L("Toggled performance overlay.", "FPS göstergesi değiştirildi.", "Leistungs-Overlay umgeschaltet.");
            }
            else if (Regex.IsMatch(low, @"\b(screenshot|capture screen|snap screen|ekran görüntüsü al|bildschirmfoto)\b"))
            {
                _hydraParity?.CaptureGameScreenshot();
                actionTaken = "capture:screenshot"; reply = L("Saved high-res game screenshot.", "Ekran görüntüsü kaydedildi.", "Screenshot gespeichert.");
            }
            else if (Regex.IsMatch(low, @"\b(save clip|replay clip|instant replay|bookmark|klip kaydet|clip speichern)\b"))
            {
                _steamParity?.HandleBookmarkOrReplayHotkey();
                actionTaken = "capture:replay"; reply = L("Saved instant replay clip.", "Anlık oyun klibi kaydedildi.", "Sofortwiederholung gespeichert.");
            }
            else if (Regex.IsMatch(low, @"\b(movie night|cinema mode|sinema modu|kinoabend)\b"))
            {
                await RunSceneAsync("movie_night", L("Activated Movie Night scene.", "Sinema Gecesi sahnesi etkinleştirildi.", "Kinoabend-Szene aktiviert."));
            }
            else if (Regex.IsMatch(low, @"\b(couch co-?op|split screen|eşli oyun modu)\b"))
            {
                await RunSceneAsync("couch_coop", L("Activated Couch Co-Op scene.", "Kanepe Eşli Oyun sahnesi etkinleştirildi.", "Couch-Koop-Szene aktiviert."));
            }
            else if (Regex.IsMatch(low, @"\b(desk solo|solo gaming|masa modu)\b"))
            {
                await RunSceneAsync("desk_solo", L("Activated Desk Solo scene.", "Masa Oyun sahnesi etkinleştirildi.", "Desk-Solo-Szene aktiviert."));
            }
            else if (_pcPilot != null && ClassifyVoiceIntent(raw, _pcPilot.IsEnabled, _pcPilot.ShouldPauseForGaming()) is var pilotIntent
                     && pilotIntent is "pilot_mission" or "pilot_blocked_gaming")
            {
                if (pilotIntent == "pilot_blocked_gaming")
                {
                    route = "pc_pilot";
                    ok = false;
                    actionTaken = "pilot:paused_gaming";
                    reply = L(
                        "Desktop Pilot is paused while a fullscreen game is active.",
                        "Tam ekran oyun açıkken Masaüstü Pilot duraklatıldı.",
                        "Desktop-Pilot ist pausiert, während ein Vollbildspiel aktiv ist.");
                }
                else
                {
                    route = "pc_pilot";
                    actionTaken = "pilot:start_mission";
                    _ = Task.Run(() => _pcPilot.StartMissionAsync(raw, source: "voice", playbook: "desktop", externalCt: CancellationToken.None));
                    reply = L(
                        "Starting PC Pilot mission now. Press Ctrl Alt Escape anytime to stop.",
                        "PC Pilot görevi başlatılıyor. İstediğiniz zaman Ctrl Alt Escape ile durdurabilirsiniz.",
                        "Starte PC-Pilot-Aufgabe jetzt. Drücke jederzeit Strg Alt Escape zum Stoppen.");
                }
            }
            else if (cfg.RouteUnknownToAiCopilot && _aiAssistant != null)
            {
                route = "ai_copilot";
                actionTaken = "ai_chat";
                var payload = JsonSerializer.SerializeToElement(new { message = raw, useRigContext = true, useWebResearch = true });
                var aiRes = await _aiAssistant.ChatAsync(payload);
                using var doc = JsonDocument.Parse(JsonSerializer.Serialize(aiRes, JsonOpts));
                if (doc.RootElement.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True
                    && doc.RootElement.TryGetProperty("message", out var msgEl) && msgEl.TryGetProperty("content", out var cEl))
                {
                    reply = cEl.GetString() ?? "Done.";
                }
                else
                {
                    ok = false;
                    reply = doc.RootElement.TryGetProperty("message", out var errEl) ? (errEl.GetString() ?? "AI Copilot is offline.") : "AI Copilot is offline.";
                }
            }
            else
            {
                route = "fallback";
                ok = false;
                actionTaken = "unmatched";
                reply = $"Heard '{raw}'. Try commands like 'Switch to TV', 'Mute mic', 'GPU quiet', 'Toggle overlay', 'Save clip', or enable AI Copilot routing.";
            }
        }
        catch (Exception ex)
        {
            ok = false;
            reply = $"Voice command failed: {ex.Message}";
        }

        bool spoke = false;
        if (shouldSpeak && !string.IsNullOrWhiteSpace(reply))
        {
            spoke = await SpeakTextMultilingualAsync(reply, detectedLang);
        }

        var result = new VoiceCommandResult(ok, raw, route, actionTaken, reply, spoke, detail);
        _voiceHistory.Enqueue(result);
        while (_voiceHistory.Count > 25) _voiceHistory.TryDequeue(out _);
        _runner.Log("Voice Copilot", $"[{route}] \"{raw}\" -> {actionTaken}");
        LiveEventBus.Emit(
            category: "action_applied",
            title: $"Voice Copilot: \"{ProcessRunner.SanitizeSingleLine(raw, 48)}\"",
            summary: ProcessRunner.SanitizeSingleLine(reply, 180),
            severity: ok ? "success" : "warn",
            refreshTargets: route == "ai_copilot" ? new[] { "ai", "dashboard" } : new[] { "dashboard" },
            jumpTarget: route == "ai_copilot" ? new LiveEventJumpTarget { Tab = "tab-assistant", Label = "Open AI Copilot" } : null,
            source: "Voice Copilot");
        return result;
    }

    // =========================================================================
    // 2A. MULTILINGUAL TEXT-TO-SPEECH (NATURAL NEURAL TR/DE/EN + OFFLINE SAPI5 + INSTANT STOP)
    // =========================================================================
    private static readonly Lock TtsLock = new();
    private static CancellationTokenSource? _activeTtsCts;
    private static IWavePlayer? _activeTtsWaveOut;
    private static dynamic? _activeSapiVoice;
    private static volatile bool _isSpeakingFlag;

    public bool IsSpeaking => _isSpeakingFlag;

    public static string DetectTextLanguage(string? text, string? hintLang = null)
    {
        string s = (text ?? "").Trim();
        if (s.Length > 0)
        {
            // Unique Turkish letters (ç, Ç, ğ, Ğ, ş, Ş, ı, İ) or common Turkish words/commands (including ASCII-typed Turkish & ö/ü words)
            if (Regex.IsMatch(s, @"[çÇğĞşŞıİ]") ||
                Regex.IsMatch(s, @"(?i)\b(bir|için|icin|olarak|değil|degil|evet|hayır|hayir|merhaba|selam|oyun|oyunu|oynayalim|film|filmler|müzik|muzik|nasıl|nasil|nedir|lütfen|lutfen|tamam|var|yok|göre|daha|göster|goster|gizle|kapat|kaydet|klip|ekran|televizyon|sessiz|ses|sesli|dublaj|altyazi|hangi|öner|güncelle|guncelle|monitör|masaüstü|tesekkurler|arkadas|yardim|bilgisayar|hazir)\b"))
                return "tr";

            // German umlauts/ß + common German articles/pronouns/verbs/nouns (works even on umlaut-free German sentences!)
            if (Regex.IsMatch(s, @"[ß]") ||
                (Regex.IsMatch(s, @"[äöüÄÖÜ]") && !Regex.IsMatch(s, @"(?i)\b(the|and|with|for|you|your)\b")) ||
                Regex.IsMatch(s, @"(?i)\b(der|die|das|den|dem|ein|eine|einem|einen|ist|sind|wurde|hallo|danke|bitte|und|nicht|für|auf|mit|oder|aber|wie|was|welche|welches|ich|wir|mein|meine|dein|deine|deutsch|deutsche|sprachausgabe|stimme|bereit|jetzt|heute|anzeige|umgeschaltet|einstellungen|spiele|speichern|stumm|einschalten|ausschalten|fernseher|grafikkarte|temperatur|leise|funktioniert|einwandfrei|bildschirmfoto|kinoabend)\b"))
                return "de";

            // Strong English markers override a stale hint when the AI replied in English
            if (Regex.IsMatch(s, @"(?i)\b(the|your|with|from|switched|enabled|disabled|found|here|check|click|install|download|hello|ready|what|should|tonight|works|cleanly)\b"))
                return "en";
        }

        string h = (hintLang ?? "").Trim().ToLowerInvariant();
        if (h is "tr" or "de" or "en" or "fr" or "es" or "it" or "pt" or "ru" or "ja" or "ko" or "ar")
            return h;
        return "en";
    }

    public static string CleanTextForSpeech(string? raw, int maxChars = 460)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string s = raw;
        s = Regex.Replace(s, @"```[\s\S]*?```", " ");
        s = Regex.Replace(s, @"`([^`]+)`", "$1");
        s = Regex.Replace(s, @"\[([^\]]+)\]\([^\)]+\)", "$1");
        s = Regex.Replace(s, @"https?://\S+", " ");
        s = Regex.Replace(s, @"[*#_~>|]+", " ");
        s = Regex.Replace(s, @"\s+", " ").Trim();
        if (s.Length > maxChars)
        {
            int cut = s.LastIndexOfAny(new[] { '.', '!', '?' }, maxChars);
            s = cut >= 120 ? s[..(cut + 1)] : (s[..maxChars].TrimEnd() + "...");
        }
        return s;
    }

    public object StopSpeaking()
    {
        lock (TtsLock)
        {
            _isSpeakingFlag = false;
            try { _activeTtsCts?.Cancel(); } catch { }
            try { _activeTtsCts?.Dispose(); } catch { }
            _activeTtsCts = null;

            try { _activeTtsWaveOut?.Stop(); } catch { }
            try { _activeTtsWaveOut?.Dispose(); } catch { }
            _activeTtsWaveOut = null;

            if (_activeSapiVoice != null)
            {
                try
                {
                    // SVSFlagsAsync (1) | SVSFPurgeBeforeSpeak (2) = 3 -> immediately stops ongoing speech
                    _activeSapiVoice.Speak("", 3);
                }
                catch { }
            }
        }
        return new { ok = true, isSpeaking = false, message = "Stopped voice playback." };
    }

    private static bool HasLocalSapiVoiceForLang(string lang2)
    {
        string wantedHex = lang2.ToLowerInvariant() switch
        {
            "tr" => "41f",
            "de" => "407",
            "en" => "409",
            "fr" => "40c",
            "es" => "c0a",
            "ru" => "419",
            "ja" => "411",
            _ => "409"
        };
        try
        {
            var sapiType = Type.GetTypeFromProgID("SAPI.SpVoice");
            if (sapiType == null) return false;
            dynamic v = Activator.CreateInstance(sapiType)!;
            dynamic voices = v.GetVoices();
            int count = (int)voices.Count;
            for (int i = 0; i < count; i++)
            {
                dynamic tok = voices.Item(i);
                string attr = ((string)(tok.GetAttribute("Language") ?? "")).ToLowerInvariant();
                if (attr.Contains(wantedHex, StringComparison.OrdinalIgnoreCase) ||
                    (wantedHex == "409" && attr.EndsWith("09", StringComparison.OrdinalIgnoreCase)))
                    return true;
            }
        }
        catch { }
        return false;
    }

    public async Task<bool> SpeakTextMultilingualAsync(string text, string? langHint = null)
    {
        MobileRemoteAndVoiceConfig cfg;
        lock (_lock) cfg = _cfg;
        if (cfg.TtsMode is "silent" or "toast_only" || cfg.TtsVolumePct <= 0)
            return false;

        string clean = CleanTextForSpeech(text);
        if (string.IsNullOrWhiteSpace(clean)) return false;

        string lang = DetectTextLanguage(clean, string.IsNullOrWhiteSpace(langHint) ? cfg.VoiceLanguage : langHint);
        StopSpeaking();

        CancellationTokenSource myCts;
        lock (TtsLock)
        {
            myCts = new CancellationTokenSource();
            _activeTtsCts = myCts;
            _isSpeakingFlag = true;
        }

        bool cloudStrictNoFallback = _wave5Perks != null && _wave5Perks.IsCloudTtsActiveWithoutOfflineFallback();
        bool preferNeural = cloudStrictNoFallback || cfg.TtsMode is "neural_auto" or "" || !HasLocalSapiVoiceForLang(lang);
        if (preferNeural)
        {
            // Stream & play natural multilingual neural speech asynchronously (Wave 5 Cartesia/ElevenLabs/Deepgram/Edge -> Free Neural MP3 -> Offline SAPI5)
            bool startedNeural = await TryStartNeuralMultilingualTtsAsync(clean, lang, cfg.TtsVolumePct, cfg.TtsRate, myCts, _wave5Perks, allowFreeTranslateFallback: !cloudStrictNoFallback);
            if (startedNeural) return true;
            if (cloudStrictNoFallback)
            {
                lock (TtsLock) { if (ReferenceEquals(_activeTtsCts, myCts)) _isSpeakingFlag = false; }
                return false;
            }
        }

        // Offline Windows SAPI5 fallback (with exact language voice selection: English Zira/David vs German Hedda vs Turkish Tolga)
        bool okSapi = SpeakViaOfflineWindowsSapi(clean, cfg.TtsVolumePct, cfg.TtsRate, lang);
        if (!okSapi)
        {
            lock (TtsLock) { if (ReferenceEquals(_activeTtsCts, myCts)) _isSpeakingFlag = false; }
        }
        return okSapi;
    }

    private static List<string> SplitSpeechChunks(string text, int maxChunkLen = 170)
    {
        var chunks = new List<string>();
        var sentences = Regex.Split(text, @"(?<=[.!?।])\s+");
        var cur = new StringBuilder();
        foreach (var s in sentences)
        {
            string trimmed = s.Trim();
            if (trimmed.Length == 0) continue;
            if (cur.Length > 0 && cur.Length + 1 + trimmed.Length > maxChunkLen)
            {
                chunks.Add(cur.ToString());
                cur.Clear();
            }
            if (trimmed.Length > maxChunkLen)
            {
                if (cur.Length > 0) { chunks.Add(cur.ToString()); cur.Clear(); }
                int idx = 0;
                while (idx < trimmed.Length)
                {
                    int len = Math.Min(maxChunkLen, trimmed.Length - idx);
                    if (idx + len < trimmed.Length)
                    {
                        int sp = trimmed.LastIndexOf(' ', idx + len - 1, len);
                        if (sp > idx + 40) len = sp - idx;
                    }
                    chunks.Add(trimmed.Substring(idx, len).Trim());
                    idx += len;
                }
            }
            else
            {
                if (cur.Length > 0) cur.Append(' ');
                cur.Append(trimmed);
            }
        }
        if (cur.Length > 0) chunks.Add(cur.ToString());
        return chunks;
    }

    private static async Task<bool> TryStartNeuralMultilingualTtsAsync(
        string cleanText,
        string lang2,
        int volumePct,
        int ttsRate,
        CancellationTokenSource cts,
        Wave5CloudPerksAndEcosystemService? wave5Perks = null,
        bool allowFreeTranslateFallback = true)
    {
        var chunks = SplitSpeechChunks(cleanText, 170);
        if (chunks.Count == 0) return false;

        async Task<byte[]?> ResolveChunkMp3Async(string chunk)
        {
            if (wave5Perks != null)
            {
                var (cloudMp3, cloudProv) = await wave5Perks.TrySynthesizeCloudNeuralTtsMp3Async(chunk, lang2, ttsRate, cts.Token);
                if (cloudMp3 != null && cloudMp3.Length >= 256) return cloudMp3;
                if (cloudProv == "cloud_failed_no_fallback" || !allowFreeTranslateFallback)
                    return null;
            }
            if (!allowFreeTranslateFallback) return null;
            return await FetchNeuralTtsChunkMp3Async(chunk, lang2, ttsRate, cts.Token);
        }

        byte[]? firstMp3;
        try
        {
            firstMp3 = await ResolveChunkMp3Async(chunks[0]);
            if (firstMp3 == null || firstMp3.Length < 256) return false;
        }
        catch
        {
            return false;
        }

        float vol = Math.Clamp(volumePct / 100f, 0f, 1f);
        _ = Task.Run(async () =>
        {
            try
            {
                for (int i = 0; i < chunks.Count && !cts.IsCancellationRequested; i++)
                {
                    byte[]? mp3 = i == 0 ? firstMp3 : await ResolveChunkMp3Async(chunks[i]);
                    if (mp3 == null || mp3.Length < 256 || cts.IsCancellationRequested) break;

                    using var ms = new MemoryStream(mp3);
                    using var reader = new Mp3FileReader(ms);
                    var sampleProvider = new VolumeSampleProvider(reader.ToSampleProvider()) { Volume = vol };
#pragma warning disable CS0618
                    using var waveOut = new WasapiOut(AudioClientShareMode.Shared, 80);
#pragma warning restore CS0618
                    var doneTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    waveOut.PlaybackStopped += (_, _) => doneTcs.TrySetResult(true);
                    lock (TtsLock)
                    {
                        if (cts.IsCancellationRequested) break;
                        _activeTtsWaveOut = waveOut;
                    }
                    waveOut.Init(sampleProvider);
                    waveOut.Play();

                    using var reg = cts.Token.Register(() =>
                    {
                        try { waveOut.Stop(); } catch { }
                        doneTcs.TrySetResult(false);
                    });
                    await doneTcs.Task;
                }
            }
            catch { }
            finally
            {
                lock (TtsLock)
                {
                    if (ReferenceEquals(_activeTtsCts, cts))
                    {
                        _isSpeakingFlag = false;
                        _activeTtsWaveOut = null;
                    }
                }
            }
        });
        return true;
    }

    private static async Task<byte[]?> FetchNeuralTtsChunkMp3Async(string chunk, string lang2, int ttsRate, CancellationToken ct)
    {
        string speedParam = ttsRate <= -2 ? "&ttsspeed=0.24" : "&ttsspeed=1";
        string url = $"https://translate.googleapis.com/translate_tts?ie=UTF-8&client=tw-ob&tl={Uri.EscapeDataString(lang2)}&q={Uri.EscapeDataString(chunk)}{speedParam}";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent", AppVersionInfo.BrowserUserAgent);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
        using var resp = await SharedHttp.SendAsync(req, timeoutCts.Token);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadAsByteArrayAsync(timeoutCts.Token);
    }

    public static bool SpeakViaOfflineWindowsSapi(string text, int volumePct = 85, int rate = 1, string? lang2 = null)
    {
        if (string.IsNullOrWhiteSpace(text) || volumePct <= 0) return false;
        string wantedHex = (lang2 ?? DetectTextLanguage(text)).ToLowerInvariant() switch
        {
            "tr" => "41f",
            "de" => "407",
            "fr" => "40c",
            "es" => "c0a",
            "ru" => "419",
            _ => "409"
        };
        try
        {
            lock (TtsLock)
            {
                if (_activeSapiVoice == null)
                {
                    var sapiType = Type.GetTypeFromProgID("SAPI.SpVoice");
                    if (sapiType == null) return false;
                    _activeSapiVoice = Activator.CreateInstance(sapiType)!;
                }

                // Match installed SAPI5 voice token to target language so German Hedda never reads English replies!
                try
                {
                    dynamic voices = _activeSapiVoice.GetVoices();
                    int count = (int)voices.Count;
                    for (int i = 0; i < count; i++)
                    {
                        dynamic tok = voices.Item(i);
                        string attr = ((string)(tok.GetAttribute("Language") ?? "")).ToLowerInvariant();
                        if (attr.Contains(wantedHex, StringComparison.OrdinalIgnoreCase) ||
                            (wantedHex == "409" && attr.EndsWith("09", StringComparison.OrdinalIgnoreCase)))
                        {
                            _activeSapiVoice.Voice = tok;
                            break;
                        }
                    }
                }
                catch { }

                _activeSapiVoice.Volume = Math.Clamp(volumePct, 0, 100);
                _activeSapiVoice.Rate = Math.Clamp(rate, -5, 5);
                // SVSFlagsAsync (1) | SVSFPurgeBeforeSpeak (2) = 3
                _activeSapiVoice.Speak(text, 3);
                _isSpeakingFlag = true;
            }
            _ = Task.Run(async () =>
            {
                await Task.Delay(Math.Clamp(text.Length * 65, 1200, 18000));
                lock (TtsLock) { if (_activeTtsWaveOut == null) _isSpeakingFlag = false; }
            });
            return true;
        }
        catch { return false; }
    }

    // =========================================================================
    // 2B. WHISPER MULTILINGUAL AUTO-INSTALLER + INTERACTIVE PUSH-TO-TALK MIC + VAD
    // =========================================================================
    private int _whisperInstalling;
    private volatile int _whisperInstallPct;
    private string _whisperInstallPhase = "";

    private readonly Lock _micSessionLock = new();
    private WaveIn? _liveWaveIn;
    private WaveFileWriter? _liveWaveWriter;
    private string _liveWavPath = "";
    private string _liveMicLang = "auto";
    private DateTime _liveMicStartedUtc = DateTime.MinValue;
    private DateTime _liveMicLastSpeechUtc = DateTime.MinValue;
    private volatile bool _liveMicSawSpeech;
    private volatile bool _liveMicAutoStopReady;
    private volatile int _liveMicLevelPct;
    private int _liveMicSpeechFrames;

    public bool IsInteractiveMicRecording
    {
        get { lock (_micSessionLock) return _liveWaveIn != null; }
    }

    public static string? ResolveWhisperServerExe()
    {
        string? cliExe = ResolveWhisperCliExe();
        if (!string.IsNullOrEmpty(cliExe))
        {
            string sibling = Path.Combine(Path.GetDirectoryName(cliExe) ?? "", "whisper-server.exe");
            if (File.Exists(sibling)) return sibling;
        }

        string whisperDir = Path.Combine(ProcessRunner.GameToolsDir, @"LocalAI\whisper-cpp");
        string[] directCandidates =
        {
            Path.Combine(whisperDir, "whisper-server.exe"),
            Path.Combine(whisperDir, "Release", "whisper-server.exe"),
            Path.Combine(whisperDir, "bin", "whisper-server.exe"),
            Path.Combine(whisperDir, "build", "bin", "Release", "whisper-server.exe")
        };
        foreach (var c in directCandidates)
            if (File.Exists(c)) return c;

        if (Directory.Exists(whisperDir))
        {
            try
            {
                var found = Directory.EnumerateFiles(whisperDir, "whisper-server.exe", SearchOption.AllDirectories).FirstOrDefault();
                if (!string.IsNullOrEmpty(found)) return found;
            }
            catch { }
        }
        return null;
    }

    public static bool IsWarmWhisperServerAlive()
    {
        lock (WarmWhisperLock)
        {
            return _warmWhisperProc != null && !_warmWhisperProc.HasExited;
        }
    }

    private static int _activeWhisperCalls;
    internal static bool TryParkOwnedWhisper(bool checkIdleTime=false)
    {
        if(!WarmWhisperGate.Wait(0))return false;
        try
        {
            lock(WarmWhisperLock)
            {
                if(_warmWhisperProc==null || _activeWhisperCalls!=0 ||
                    checkIdleTime && DateTime.UtcNow-_lastWarmWhisperUseUtc<TimeSpan.FromMinutes(10))return false;
                return StopWarmWhisperServerStatic("Parked idle UCC dictation model")==1;
            }
        }
        finally {WarmWhisperGate.Release();}
    }

    public static int StopWarmWhisperServerStatic(string reason = "Stopped warm whisper-server")
    {
        Process? proc;
        CancellationTokenSource? idleCts;
        lock (WarmWhisperLock)
        {
            proc = _warmWhisperProc;
            _warmWhisperProc = null;
            _warmWhisperLoadedModel = "";
            idleCts = _warmWhisperIdleCts;
            _warmWhisperIdleCts = null;
        }

        try { idleCts?.Cancel(); } catch { }
        try { idleCts?.Dispose(); } catch { }

        if (proc == null) return 0;
        int stopped = 0;
        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
                stopped=proc.WaitForExit(1500)?1:0;
            }
        }
        catch { }
        finally { try { proc.Dispose(); } catch { } }
        return stopped;
    }

    private static async Task<bool> EnsureWarmWhisperServerReadyAsync(string serverExe, string modelPath, CancellationToken ct)
    {
        if (PcProfileManager.PortableIsolatedMode || NativeAutomationWatchersService.IsAnyGameActiveStatic)
            return false;

        await WarmWhisperGate.WaitAsync(ct);
        try
        {
            lock (WarmWhisperLock)
            {
                if (_warmWhisperProc != null && !_warmWhisperProc.HasExited
                    && string.Equals(_warmWhisperLoadedModel, modelPath, StringComparison.OrdinalIgnoreCase))
                {
                    _lastWarmWhisperUseUtc = DateTime.UtcNow;
                }
            }

            if (IsWarmWhisperServerAlive())
            {
                try
                {
                    using var pingCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    pingCts.CancelAfter(TimeSpan.FromMilliseconds(900));
                    using var pingResp = await WarmWhisperHttp.GetAsync($"http://127.0.0.1:{WarmWhisperPort}/", pingCts.Token);
                    if (pingResp.IsSuccessStatusCode) return true;
                }
                catch { }
                StopWarmWhisperServerStatic("Restarting unresponsive warm whisper-server");
            }

            int threads = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
            var psi = new ProcessStartInfo
            {
                FileName = serverExe,
                WorkingDirectory = Path.GetDirectoryName(serverExe) ?? ProcessRunner.GameToolsDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("-m");
            psi.ArgumentList.Add(modelPath);
            psi.ArgumentList.Add("--host");
            psi.ArgumentList.Add("127.0.0.1");
            psi.ArgumentList.Add("--port");
            psi.ArgumentList.Add(WarmWhisperPort.ToString());
            psi.ArgumentList.Add("-t");
            psi.ArgumentList.Add(threads.ToString());
            psi.ArgumentList.Add("-l");
            psi.ArgumentList.Add("auto");

            var proc = Process.Start(psi);
            if (proc == null) return false;
            UniversalPlatformResolver.DisableProcessEcoQosAndBoost(proc, boostAboveNormal: false);
            try { if (WarmWhisperKillJob != IntPtr.Zero) AssignProcessToJobObject(WarmWhisperKillJob, proc.Handle); } catch { }
            proc.OutputDataReceived += (_, _) => { };
            proc.ErrorDataReceived += (_, _) => { };
            try { proc.BeginOutputReadLine(); proc.BeginErrorReadLine(); } catch { }

            var watchCts = new CancellationTokenSource();
            lock (WarmWhisperLock)
            {
                _warmWhisperProc = proc;
                _warmWhisperLoadedModel = modelPath;
                _lastWarmWhisperUseUtc = DateTime.UtcNow;
                _warmWhisperIdleCts = watchCts;
            }

            // Background 10-minute idle & 3D game launch auto-eviction watchdog
            _ = Task.Run(async () =>
            {
                try
                {
                    while (!watchCts.Token.IsCancellationRequested)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(12), watchCts.Token);
                        if (!IsWarmWhisperServerAlive()) break;
                        if(TryParkOwnedWhisper(checkIdleTime:true))break;
                    }
                }
                catch (OperationCanceledException) { }
                catch { }
            }, watchCts.Token);

            var deadline = DateTime.UtcNow.AddSeconds(14);
            while (DateTime.UtcNow < deadline && !proc.HasExited && !ct.IsCancellationRequested)
            {
                try
                {
                    using var hCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    hCts.CancelAfter(TimeSpan.FromMilliseconds(900));
                    using var r = await WarmWhisperHttp.GetAsync($"http://127.0.0.1:{WarmWhisperPort}/", hCts.Token);
                    if (r.IsSuccessStatusCode) return true;
                }
                catch { }
                await Task.Delay(220, ct);
            }

            StopWarmWhisperServerStatic("whisper-server failed startup readiness probe");
            return false;
        }
        finally
        {
            WarmWhisperGate.Release();
        }
    }

    public static async Task<(bool Ok, string Output, string Engine)> TryTranscribeViaWarmWhisperServerAsync(
        string wavPath,
        string whisperLang = "auto",
        string responseFormat = "json",
        CancellationToken ct = default)
    {
        string? serverExe = ResolveWhisperServerExe();
        string? modelPath = ResolveWhisperModelPath();
        if (string.IsNullOrEmpty(serverExe) || string.IsNullOrEmpty(modelPath) || !File.Exists(wavPath))
            return (false, "", "none");

        string fmt = string.Equals(responseFormat, "srt", StringComparison.OrdinalIgnoreCase) ? "srt" : "json";
        lock(WarmWhisperLock)_activeWhisperCalls++;
        try
        {
            if (!await EnsureWarmWhisperServerReadyAsync(serverExe, modelPath, ct))
                return (false,"","none");
            lock (WarmWhisperLock) _lastWarmWhisperUseUtc = DateTime.UtcNow;
            using var form = new MultipartFormDataContent();
            byte[] wavBytes = await File.ReadAllBytesAsync(wavPath, ct);
            var filePart = new ByteArrayContent(wavBytes);
            filePart.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
            form.Add(filePart, "file", "clip.wav");
            form.Add(new StringContent("0.0"), "temperature");
            form.Add(new StringContent(fmt), "response_format");
            string normLang = string.IsNullOrWhiteSpace(whisperLang) ? "auto" : whisperLang.Trim().ToLowerInvariant();
            form.Add(new StringContent(normLang), "language");

            using var resp = await WarmWhisperHttp.PostAsync($"http://127.0.0.1:{WarmWhisperPort}/inference", form, ct);
            if (!resp.IsSuccessStatusCode)
                return (false, "", "none");

            string raw = await resp.Content.ReadAsStringAsync(ct);
            lock (WarmWhisperLock) _lastWarmWhisperUseUtc = DateTime.UtcNow;

            if (fmt == "srt")
            {
                return (!string.IsNullOrWhiteSpace(raw), raw.Trim(), $"whisper-server warm ({Path.GetFileNameWithoutExtension(modelPath)})");
            }

            string text = raw;
            if (raw.TrimStart().StartsWith('{'))
            {
                using var doc = JsonDocument.Parse(raw);
                if (doc.RootElement.TryGetProperty("text", out var tEl))
                    text = tEl.GetString() ?? "";
            }
            string cleaned = ScrubWhisperTranscript(text);
            if (!string.IsNullOrWhiteSpace(cleaned))
                return (true, cleaned, $"whisper-server warm ({Path.GetFileNameWithoutExtension(modelPath)})");
        }
        catch { }
        finally {lock(WarmWhisperLock)_activeWhisperCalls--;}

        return (false, "", "none");
    }

    public static async Task<(bool Ok, string Output, string Engine)> TryTranscribeWithLocalWhisperStaticAsync(
        string wavPath,
        string? language = null,
        string responseFormat = "json",
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(wavPath) || !File.Exists(wavPath))
            return (false, "", "none");

        string lang = (language ?? "auto").Trim().ToLowerInvariant();
        string whisperLang = lang is "tr" or "de" or "en" or "fr" or "es" or "it" or "pt" or "ru" or "ja" or "ko" or "ar" ? lang : "auto";

        var warm = await TryTranscribeViaWarmWhisperServerAsync(wavPath, whisperLang, responseFormat, ct);
        if (warm.Ok && !string.IsNullOrWhiteSpace(warm.Output))
            return warm;

        string? cliExe = ResolveWhisperCliExe();
        string? modelPath = ResolveWhisperModelPath();
        if (string.IsNullOrEmpty(cliExe) || string.IsNullOrEmpty(modelPath))
            return (false, "", "none");

        int threads = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
        var args = new List<string> { "-m", modelPath, "-f", wavPath, "-l", whisperLang, "-t", threads.ToString(), "-np" };
        if (!string.Equals(responseFormat, "srt", StringComparison.OrdinalIgnoreCase))
            args.Add("-nt");
        else
            args.Add("-osrt");

        var res = await ProcessRunner.RunAndCaptureTextFastAsync(cliExe, args, 28000, Path.GetDirectoryName(cliExe), ct);
        if (res.ExitCode == 0 && !string.IsNullOrWhiteSpace(res.StdOut))
        {
            string outText = string.Equals(responseFormat, "srt", StringComparison.OrdinalIgnoreCase)
                ? res.StdOut.Trim()
                : ScrubWhisperTranscript(res.StdOut);
            if (!string.IsNullOrWhiteSpace(outText))
                return (true, outText, $"whisper.cpp ({Path.GetFileNameWithoutExtension(modelPath)})");
        }
        return (false, "", "none");
    }

    public static string? ResolveWhisperCliExe()
    {
        string whisperDir = Path.Combine(ProcessRunner.GameToolsDir, @"LocalAI\whisper-cpp");
        string[] directCandidates =
        {
            Path.Combine(whisperDir, "whisper-cli.exe"),
            Path.Combine(whisperDir, "Release", "whisper-cli.exe"),
            Path.Combine(whisperDir, "bin", "whisper-cli.exe"),
            Path.Combine(whisperDir, "build", "bin", "Release", "whisper-cli.exe")
        };
        foreach (var c in directCandidates)
            if (File.Exists(c)) return c;

        if (Directory.Exists(whisperDir))
        {
            try
            {
                var found = Directory.EnumerateFiles(whisperDir, "whisper-cli.exe", SearchOption.AllDirectories).FirstOrDefault();
                if (!string.IsNullOrEmpty(found)) return found;
            }
            catch { }
        }
        return null;
    }

    public static string? ResolveWhisperModelPath()
    {
        string whisperDir = Path.Combine(ProcessRunner.GameToolsDir, @"LocalAI\whisper-cpp");
        if (!Directory.Exists(whisperDir)) return null;
        try
        {
            var models = Directory.EnumerateFiles(whisperDir, "*.bin", SearchOption.AllDirectories)
                .Where(f =>
                {
                    string name = Path.GetFileName(f);
                    if (name.Contains("for-tests", StringComparison.OrdinalIgnoreCase)) return false;
                    try { return new FileInfo(f).Length >= 25L * 1024 * 1024; } catch { return false; }
                })
                .OrderByDescending(f =>
                {
                    string n = Path.GetFileName(f).ToLowerInvariant();
                    if (n.Contains("large")) return 5;
                    if (n.Contains("medium")) return 4;
                    if (n.Contains("small")) return 3;
                    if (n.Contains("base") && !n.Contains(".en.")) return 2;
                    return 1;
                })
                .ToList();
            return models.FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    public async Task<object> InstallOrEnsureWhisperAsync(string tier = "large-v3-turbo", CancellationToken ct = default)
    {
        string rawTier = (tier ?? "large-v3-turbo").Trim().ToLowerInvariant();
        string normTier = rawTier switch
        {
            "large-v3-turbo" or "turbo" or "large" => "large-v3-turbo-q5_0",
            "small" => "small",
            _ => "base"
        };
        string whisperDir = Path.Combine(ProcessRunner.GameToolsDir, @"LocalAI\whisper-cpp");
        string modelsDir = Path.Combine(whisperDir, "models");
        Directory.CreateDirectory(modelsDir);

        string? existingExe = ResolveWhisperCliExe();
        string? existingModel = ResolveWhisperModelPath();
        bool wantUpgrade = (normTier.Contains("large", StringComparison.OrdinalIgnoreCase) && (existingModel == null || !Path.GetFileName(existingModel).Contains("large", StringComparison.OrdinalIgnoreCase)))
                        || (normTier == "small" && (existingModel == null || (!Path.GetFileName(existingModel).Contains("small", StringComparison.OrdinalIgnoreCase) && !Path.GetFileName(existingModel).Contains("large", StringComparison.OrdinalIgnoreCase))));
        if (!string.IsNullOrEmpty(existingExe) && !string.IsNullOrEmpty(existingModel) && !wantUpgrade)
        {
            return new
            {
                ok = true,
                alreadyInstalled = true,
                whisperExe = existingExe,
                modelPath = existingModel,
                modelName = Path.GetFileName(existingModel),
                message = $"Offline Multilingual Whisper engine ready ({Path.GetFileName(existingModel)})."
            };
        }

        if (Interlocked.CompareExchange(ref _whisperInstalling, 1, 0) != 0)
        {
            return new
            {
                ok = false,
                installing = true,
                pct = _whisperInstallPct,
                phase = _whisperInstallPhase,
                message = $"Whisper multilingual voice installer is already running ({_whisperInstallPct}% — {_whisperInstallPhase})..."
            };
        }

        try
        {
            // Step 1: Download whisper-bin-x64.zip if whisper-cli.exe is not present yet (e.g. fresh Friend PC)
            if (string.IsNullOrEmpty(existingExe))
            {
                _whisperInstallPhase = "Downloading official whisper.cpp x64 engine (~4.5 MB)...";
                _whisperInstallPct = 5;
                string zipUrl = "https://github.com/ggml-org/whisper.cpp/releases/download/v1.7.6/whisper-bin-x64.zip";
                try
                {
                    string? relJson = await GitHubReleasesClient.GetJsonWithEtagAsync("https://api.github.com/repos/ggml-org/whisper.cpp/releases/latest", ct: ct);
                    if (!string.IsNullOrWhiteSpace(relJson))
                    {
                        using var relDoc = JsonDocument.Parse(relJson);
                        if (relDoc.RootElement.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                        {
                            int bestRank = 0;
                            foreach (var a in assets.EnumerateArray())
                            {
                                string aName = a.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                                string aUrl = a.TryGetProperty("browser_download_url", out var uEl) ? (uEl.GetString() ?? "") : "";
                                if (string.IsNullOrEmpty(aUrl)) continue;
                                int rank = aName.Equals("whisper-vulkan-bin-x64.zip", StringComparison.OrdinalIgnoreCase) ? 3
                                    : aName.Equals("whisper-blas-bin-x64.zip", StringComparison.OrdinalIgnoreCase) ? 2
                                    : aName.Equals("whisper-bin-x64.zip", StringComparison.OrdinalIgnoreCase) ? 1
                                    : 0;
                                if (rank > bestRank)
                                {
                                    bestRank = rank;
                                    zipUrl = aUrl;
                                }
                            }
                        }
                    }
                }
                catch { }

                string tmpZip = Path.Combine(whisperDir, $"whisper-bin-x64.{Guid.NewGuid():N}.zip");
                try
                {
                    byte[] zipBytes = await WhisperDlHttp.GetByteArrayAsync(zipUrl, ct);
                    await File.WriteAllBytesAsync(tmpZip, zipBytes, ct);
                    _whisperInstallPct = 15;
                    _whisperInstallPhase = "Extracting whisper-cli.exe...";
                    ZipFile.ExtractToDirectory(tmpZip, whisperDir, overwriteFiles: true);
                }
                finally
                {
                    if (File.Exists(tmpZip)) try { File.Delete(tmpZip); } catch { }
                }

                existingExe = ResolveWhisperCliExe();
                if (string.IsNullOrEmpty(existingExe))
                    return new { ok = false, message = "Downloaded whisper.cpp archive, but whisper-cli.exe was not found after extraction." };
            }

            // Step 2: Download multilingual ggml-large-v3-turbo-q5_0.bin (~547 MB, 99 languages incl. TR / DE / EN), ggml-small.bin, or ggml-base.bin
            if (string.IsNullOrEmpty(existingModel) || wantUpgrade)
            {
                string modelFile = $"ggml-{normTier}.bin";
                string targetModelPath = Path.Combine(modelsDir, modelFile);
                string partPath = targetModelPath + ".part";
                string hfUrl = $"https://huggingface.co/ggerganov/whisper.cpp/resolve/main/{modelFile}";

                _whisperInstallPhase = $"Downloading multilingual {modelFile} (TR / DE / EN + 96 languages)...";
                _whisperInstallPct = 18;

                using (var resp = await WhisperDlHttp.GetAsync(hfUrl, HttpCompletionOption.ResponseHeadersRead, ct))
                {
                    resp.EnsureSuccessStatusCode();
                    long total = resp.Content.Headers.ContentLength ?? (normTier.Contains("large", StringComparison.OrdinalIgnoreCase) ? 574_000_000L : (normTier == "small" ? 488_000_000L : 148_000_000L));
                    await using var netStream = await resp.Content.ReadAsStreamAsync(ct);
                    await using (var fs = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 131072, useAsync: true))
                    {
                        byte[] buf = new byte[131072];
                        long readTotal = 0;
                        int r;
                        while ((r = await netStream.ReadAsync(buf, ct)) > 0)
                        {
                            await fs.WriteAsync(buf.AsMemory(0, r), ct);
                            readTotal += r;
                            if (total > 0)
                                _whisperInstallPct = Math.Clamp(18 + (int)Math.Round(readTotal * 80.0 / total), 18, 99);
                        }
                    }
                }

                if (new FileInfo(partPath).Length < 25L * 1024 * 1024)
                {
                    try { File.Delete(partPath); } catch { }
                    return new { ok = false, message = $"Downloaded {modelFile} was incomplete." };
                }

                File.Move(partPath, targetModelPath, overwrite: true);
                existingModel = targetModelPath;
            }

            _whisperInstallPct = 100;
            _whisperInstallPhase = "Ready";
            _runner.Log("Voice Copilot", $"Installed Offline Multilingual Whisper STT ({Path.GetFileName(existingModel)}) -> {existingExe}");
            LiveEventBus.Emit(
                category: "download_finished",
                title: "Offline Multilingual Voice Engine Ready",
                summary: $"Installed whisper.cpp + {Path.GetFileName(existingModel)} (Turkish, German, English & 96+ languages work 100% offline!)",
                severity: "success",
                refreshTargets: new[] { "ai", "dashboard" },
                source: "Voice Copilot");

            return new
            {
                ok = true,
                whisperExe = existingExe,
                modelPath = existingModel,
                modelName = Path.GetFileName(existingModel),
                message = $"Installed Offline Multilingual Whisper Voice Engine ({Path.GetFileName(existingModel)}) — speak in Turkish, German, or English anytime!"
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Whisper voice engine setup failed: {ex.Message}" };
        }
        finally
        {
            _whisperInstallPhase = "";
            Interlocked.Exchange(ref _whisperInstalling, 0);
        }
    }

    public object StartInteractiveMicCapture(string? lang = null)
    {
        MobileRemoteAndVoiceConfig cfg;
        lock (_lock) cfg = _cfg;
        if (!cfg.VoiceEnabled)
            return new { ok = false, message = "Voice Copilot is toggled OFF in Voice settings." };
        if (WaveIn.DeviceCount <= 0)
            return new { ok = false, message = "No Windows capture microphone detected — check your headset mic in Audio & Mic." };

        StopSpeaking(); // Silence any ongoing TTS before opening the mic so the mic never records the assistant's own voice!

        lock (_micSessionLock)
        {
            CleanupInteractiveMicLocked(deleteWav: true);

            string tmpDir = Path.Combine(Path.GetTempPath(), "UCC-Voice");
            Directory.CreateDirectory(tmpDir);
            _liveWavPath = Path.Combine(tmpDir, $"ucc_live_{Guid.NewGuid():N}.wav");
            _liveMicLang = string.IsNullOrWhiteSpace(lang) ? cfg.VoiceLanguage : lang.Trim().ToLowerInvariant();
            _liveMicStartedUtc = DateTime.UtcNow;
            _liveMicLastSpeechUtc = DateTime.UtcNow;
            _liveMicSawSpeech = false;
            _liveMicAutoStopReady = false;
            _liveMicLevelPct = 0;
            _liveMicSpeechFrames = 0;

            var waveIn = new WaveIn
            {
                WaveFormat = new WaveFormat(16000, 16, 1),
                BufferMilliseconds = 80
            };
            var writer = new WaveFileWriter(_liveWavPath, waveIn.WaveFormat);
            bool autoStopSilence = cfg.AutoStopMicOnSilence;

            waveIn.DataAvailable += (_, e) =>
            {
                try
                {
                    lock (_micSessionLock)
                    {
                        if (_liveWaveWriter == null) return;
                        _liveWaveWriter.Write(e.Buffer, 0, e.BytesRecorded);
                    }

                    // Compute RMS level (0..100%) for live UI visual feedback + Voice Activity Detection (VAD)
                    double sumSq = 0;
                    int samples = e.BytesRecorded / 2;
                    for (int i = 0; i + 1 < e.BytesRecorded; i += 2)
                    {
                        short sample = (short)(e.Buffer[i] | (e.Buffer[i + 1] << 8));
                        double norm = sample / 32768.0;
                        sumSq += norm * norm;
                    }
                    double rms = samples > 0 ? Math.Sqrt(sumSq / samples) : 0;
                    int levelPct = Math.Clamp((int)Math.Round(rms * 380.0), 0, 100);
                    _liveMicLevelPct = levelPct;

                    var now = DateTime.UtcNow;
                    if (levelPct >= 5)
                    {
                        _liveMicLastSpeechUtc = now;
                        _liveMicSpeechFrames++;
                        if (_liveMicSpeechFrames >= 3) _liveMicSawSpeech = true;
                    }
                    else if (autoStopSilence && _liveMicSawSpeech && (now - _liveMicStartedUtc).TotalSeconds >= 1.1 && (now - _liveMicLastSpeechUtc).TotalMilliseconds >= 1750)
                    {
                        _liveMicAutoStopReady = true;
                    }
                    else if ((now - _liveMicStartedUtc).TotalSeconds >= 45.0)
                    {
                        _liveMicAutoStopReady = true;
                    }
                }
                catch { }
            };

            _liveWaveIn = waveIn;
            _liveWaveWriter = writer;
            waveIn.StartRecording();
        }

        return new
        {
            ok = true,
            recording = true,
            lang = _liveMicLang,
            whisperReady = !string.IsNullOrEmpty(ResolveWhisperCliExe()) && !string.IsNullOrEmpty(ResolveWhisperModelPath()),
            message = "Listening to your microphone — speak freely and click Stop & Send (or pause briefly)!"
        };
    }

    public object GetInteractiveMicStatus()
    {
        lock (_micSessionLock)
        {
            bool rec = _liveWaveIn != null;
            double elapsed = rec ? Math.Round((DateTime.UtcNow - _liveMicStartedUtc).TotalSeconds, 1) : 0;
            return new
            {
                ok = true,
                recording = rec,
                elapsedSec = elapsed,
                levelPct = rec ? _liveMicLevelPct : 0,
                sawSpeech = rec && _liveMicSawSpeech,
                autoStopReady = rec && _liveMicAutoStopReady,
                whisperInstalling = _whisperInstalling == 1,
                whisperInstallPct = _whisperInstallPct,
                whisperInstallPhase = _whisperInstallPhase,
                isSpeaking = IsSpeaking
            };
        }
    }

    public object CancelInteractiveMicCapture()
    {
        lock (_micSessionLock)
        {
            CleanupInteractiveMicLocked(deleteWav: true);
        }
        return new { ok = true, recording = false, message = "Cancelled microphone recording." };
    }

    private void CleanupInteractiveMicLocked(bool deleteWav)
    {
        var wi = _liveWaveIn;
        var ww = _liveWaveWriter;
        string wp = _liveWavPath;
        _liveWaveIn = null;
        _liveWaveWriter = null;
        _liveMicLevelPct = 0;
        _liveMicAutoStopReady = false;
        if (deleteWav) _liveWavPath = "";

        try { wi?.StopRecording(); } catch { }
        try { wi?.Dispose(); } catch { }
        try { ww?.Flush(); } catch { }
        try { ww?.Dispose(); } catch { }
        if (deleteWav && !string.IsNullOrEmpty(wp) && File.Exists(wp))
        {
            try { File.Delete(wp); } catch { }
        }
    }

    public async Task<object> StopAndTranscribeInteractiveMicAsync(bool executeAsVoiceCommand = false, bool? speakReply = null, CancellationToken ct = default)
    {
        string wavToProcess;
        string langToUse;
        double durationSec;
        lock (_micSessionLock)
        {
            if (_liveWaveIn == null || string.IsNullOrEmpty(_liveWavPath))
                return new { ok = false, recording = false, message = "No active microphone recording." };
            wavToProcess = _liveWavPath;
            langToUse = _liveMicLang;
            durationSec = Math.Round((DateTime.UtcNow - _liveMicStartedUtc).TotalSeconds, 1);
            _liveWavPath = "";
            CleanupInteractiveMicLocked(deleteWav: false);
        }

        try
        {
            var (okStt, transcript, engineUsed, errMsg) = await TranscribeWavFileAsync(wavToProcess, langToUse, autoBootstrapWhisper: true, ct);
            if (!okStt || string.IsNullOrWhiteSpace(transcript))
            {
                return new
                {
                    ok = false,
                    recording = false,
                    sttEngineUsed = engineUsed,
                    capturedSeconds = durationSec,
                    transcript = "",
                    message = errMsg
                };
            }

            if (executeAsVoiceCommand)
            {
                var cmdRes = await ExecuteVoiceCommandAsync(transcript, speakReply, ct);
                return new
                {
                    ok = cmdRes.Ok,
                    recording = false,
                    sttEngineUsed = engineUsed,
                    capturedSeconds = durationSec,
                    transcript = cmdRes.Transcript,
                    route = cmdRes.Route,
                    actionTaken = cmdRes.ActionTaken,
                    replyText = cmdRes.ReplyText,
                    spokeAloud = cmdRes.SpokeAloud,
                    message = $"[{engineUsed}] \"{cmdRes.Transcript}\" -> {cmdRes.ReplyText}"
                };
            }

            return new
            {
                ok = true,
                recording = false,
                sttEngineUsed = engineUsed,
                capturedSeconds = durationSec,
                transcript,
                detectedLang = DetectTextLanguage(transcript, langToUse),
                message = $"Recognized ({engineUsed}): \"{transcript}\""
            };
        }
        finally
        {
            if (File.Exists(wavToProcess))
                try { File.Delete(wavToProcess); } catch { }
        }
    }

    /// <summary>
    /// Triggered by global Ctrl+Alt+V shortcut or Couch Controller LB+RB+Back chord:
    /// First press starts interactive recording (with auto-stop on 1.75s silence after speech);
    /// pressing a second time while recording immediately stops, transcribes, executes/asks AI Copilot, and speaks reply!
    /// </summary>
    public async Task ToggleVoiceCopilotFromHotkeyOrChordAsync(string triggerSource = "hotkey")
    {
        try
        {
            if (IsInteractiveMicRecording)
            {
                await StopAndTranscribeInteractiveMicAsync(executeAsVoiceCommand: true, speakReply: true);
                return;
            }

            var startRes = StartInteractiveMicCapture();
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(startRes, JsonOpts));
            if (!doc.RootElement.TryGetProperty("ok", out var okEl) || okEl.ValueKind != JsonValueKind.True)
                return;

            string liveHk = ResolveLiveVoiceHotkeyFromWatchersConfig();
            LiveEventBus.Emit(
                category: "hardware_audio_display",
                title: "Voice Copilot Listening…",
                summary: $"Speak in Turkish, German, or English ({(triggerSource == "controller" ? "Controller LB+RB+Back" : liveHk)} — pauses auto-send after 1.7s silence)",
                severity: "info",
                source: "Voice Copilot");

            // Background watcher for hotkey/controller session: auto-transcribes as soon as silence VAD triggers!
            while (IsInteractiveMicRecording)
            {
                await Task.Delay(180);
                if (_liveMicAutoStopReady && IsInteractiveMicRecording)
                {
                    await StopAndTranscribeInteractiveMicAsync(executeAsVoiceCommand: true, speakReply: true);
                    break;
                }
            }
        }
        catch { }
    }

    public async Task<(bool Ok, string Transcript, string EngineUsed, string ErrorMessage)> TranscribeWavFileAsync(
        string wavPath,
        string? langOverride = null,
        bool autoBootstrapWhisper = true,
        CancellationToken ct = default)
    {
        MobileRemoteAndVoiceConfig cfg;
        lock (_lock) cfg = _cfg;
        if (!File.Exists(wavPath) || new FileInfo(wavPath).Length < 1024)
            return (false, "", "none", "Recorded audio was too short.");

        string lang = (string.IsNullOrWhiteSpace(langOverride) ? cfg.VoiceLanguage : langOverride).Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(lang)) lang = "auto";

        // 0A) Wave 5 Direct Cloud STT (Deepgram Nova-3 / Groq Whisper-Large-v3-Turbo / Gladia when configured)
        string cloudFailDetail = "";
        var wave5SttPol = _wave5Perks?.GetCloudSttPolicy() ?? (CloudSttActive: false, Mode: "local_only", AllowLocalWhisperFallback: true);
        if (cfg.SttMode is "auto" or "cloud_turbo" && _wave5Perks != null && wave5SttPol.CloudSttActive)
        {
            var directStt = await _wave5Perks.TryTranscribeDirectCloudSttAsync(wavPath, lang, ct);
            if (directStt.Ok && !string.IsNullOrWhiteSpace(directStt.Transcript))
                return (true, directStt.Transcript, $"wave5-cloud ({directStt.Provider})", "");
            cloudFailDetail = directStt.Provider;
        }

        // 0B) Room-Token Cloud Turbo STT (Zero-Key Cloudflare Whisper-Large-v3-Turbo / Deepgram via ucc.zuhal.dev)
        bool allowEdgeTurboStt = _wave5Perks == null || (wave5SttPol.CloudSttActive && wave5SttPol.Mode is "auto_cascade" or "cloud_turbo_edge");
        if (cfg.SttMode is "auto" or "cloud_turbo" && _cloudParty != null && allowEdgeTurboStt)
        {
            var turbo = await _cloudParty.TryTurboTranscribeWavAsync(wavPath, lang, ct);
            if (turbo.Ok && !string.IsNullOrWhiteSpace(turbo.Transcript))
                return (true, turbo.Transcript, $"cloud-turbo ({turbo.Provider})", "");
            if (string.IsNullOrEmpty(cloudFailDetail))
                cloudFailDetail = "edge_turbo_stt_unavailable";
        }

        if (_wave5Perks != null && !wave5SttPol.AllowLocalWhisperFallback && (wave5SttPol.CloudSttActive || cfg.SttMode == "cloud_turbo"))
        {
            string reason = string.IsNullOrWhiteSpace(cloudFailDetail) ? $"cloud_stt_unavailable ({wave5SttPol.Mode})" : cloudFailDetail;
            return (false, "", "cloud_stt_failed", $"Cloud STT failed ({reason}) and local Whisper fallback is disabled.");
        }

        // 1) Local Offline Multilingual Whisper (Warm whisper-server.exe :18179 -> seamless fallback to whisper-cli.exe — 99 languages incl. TR / DE / EN!)
        if (cfg.SttMode is "auto" or "whisper_cpp")
        {
            string? whisperExe = ResolveWhisperCliExe();
            string? whisperServer = ResolveWhisperServerExe();
            string? whisperModel = ResolveWhisperModelPath();
            if ((string.IsNullOrEmpty(whisperExe) && string.IsNullOrEmpty(whisperServer) || string.IsNullOrEmpty(whisperModel)) && autoBootstrapWhisper)
            {
                await InstallOrEnsureWhisperAsync("base", ct);
                whisperExe = ResolveWhisperCliExe();
                whisperServer = ResolveWhisperServerExe();
                whisperModel = ResolveWhisperModelPath();
            }

            string whisperLang = lang is "tr" or "de" or "en" or "fr" or "es" or "it" or "pt" or "ru" or "ja" or "ko" or "ar" ? lang : "auto";

            // 1A) Prefer managed warm whisper-server.exe loopback daemon (eliminates repeated 488 MB disk model reloads!)
            if (!string.IsNullOrEmpty(whisperServer) && !string.IsNullOrEmpty(whisperModel) && !(_overlay?.GetLiveSnapshot().IsGameActive ?? false))
            {
                var warmRes = await TryTranscribeViaWarmWhisperServerAsync(wavPath, whisperLang, "json", ct);
                if (warmRes.Ok && !string.IsNullOrWhiteSpace(warmRes.Output))
                    return (true, warmRes.Output, warmRes.Engine, "");
            }

            // 1B) Seamless fallback to one-shot whisper-cli.exe
            if (!string.IsNullOrEmpty(whisperExe) && !string.IsNullOrEmpty(whisperModel))
            {
                int threads = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
                var res = await _runner.RunProcessAsync(
                    whisperExe,
                    new[] { "-m", whisperModel, "-f", wavPath, "-l", whisperLang, "-t", threads.ToString(), "-nt", "-np" },
                    timeoutMs: 28000,
                    workingDir: Path.GetDirectoryName(whisperExe));

                if (res.ExitCode == 0 && !string.IsNullOrWhiteSpace(res.StdOut))
                {
                    string cleaned = ScrubWhisperTranscript(res.StdOut);
                    if (!string.IsNullOrWhiteSpace(cleaned))
                        return (true, cleaned, $"whisper.cpp ({Path.GetFileNameWithoutExtension(whisperModel)})", "");
                }
            }
        }

        // 2) Offline Windows Built-In System.Speech Fallback (with installed CultureInfo matching!)
        if (cfg.SttMode is "auto" or "windows_speech")
        {
            string tmpDir = Path.GetDirectoryName(wavPath) ?? Path.GetTempPath();
            string psPath = Path.Combine(tmpDir, $"ucc_stt_{Guid.NewGuid():N}.ps1");
            string wantedPrefix = lang switch { "de" => "de-", "tr" => "tr-", _ => "en-" };
            string psBody =
                "param([string]$Wav, [string]$Pref)\n" +
                "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8\n" +
                "Add-Type -AssemblyName System.Speech\n" +
                "$all = [System.Speech.Recognition.SpeechRecognitionEngine]::InstalledRecognizers()\n" +
                "if (-not $all -or $all.Count -eq 0) { exit 2 }\n" +
                "$chosen = $all | Where-Object { $_.Culture.Name -like \"$Pref*\" } | Select-Object -First 1\n" +
                "if (-not $chosen) { $chosen = $all | Select-Object -First 1 }\n" +
                "$rec = New-Object System.Speech.Recognition.SpeechRecognitionEngine($chosen.Id)\n" +
                "$rec.LoadGrammar((New-Object System.Speech.Recognition.DictationGrammar))\n" +
                "$rec.SetInputToWaveFile($Wav)\n" +
                "$r = $rec.Recognize()\n" +
                "if ($r) { Write-Output $r.Text }\n" +
                "$rec.Dispose()\n";
            try
            {
                await File.WriteAllTextAsync(psPath, psBody, new UTF8Encoding(false), ct);
                var res = await _runner.RunProcessAsync(ProcessRunner.PsExe, new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", psPath, "-Wav", wavPath, "-Pref", wantedPrefix }, 15000);
                string sOut = Regex.Replace((res.StdOut ?? "").Trim(), @"\s+", " ").Trim();
                if (res.ExitCode == 0 && !string.IsNullOrWhiteSpace(sOut))
                    return (true, sOut, "windows_speech", "");
            }
            catch { }
            finally { try { if (File.Exists(psPath)) File.Delete(psPath); } catch { } }
        }

        return (false, "", "none", "No clear speech was recognized — speak into your headset mic and make sure it isn't hardware-muted.");
    }

    public static string ScrubWhisperTranscript(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string s = raw;
        s = Regex.Replace(s, @"\[[^\]]*\]", " ");
        s = Regex.Replace(s, @"\([^\)]*\)", " ");
        s = Regex.Replace(s, @"\*[^\*]*\*", " ");
        s = Regex.Replace(s, @"\s+", " ").Trim();
        // Filter common Whisper pure-silence hallucinations
        if (Regex.IsMatch(s, @"^(?i)(thank you\.?|thanks for watching\.?|altyazı[:\s].*|untertitel.*|subtitles by.*|\.+)$"))
            return "";
        return s;
    }

    public async Task<object> ListenFromLocalMicAsync(int? durationSec = null, bool? speakReply = null, CancellationToken ct = default)
    {
        MobileRemoteAndVoiceConfig cfg;
        lock (_lock) cfg = _cfg;
        if (!cfg.VoiceEnabled)
            return new { ok = false, message = "Couch Voice Copilot is toggled OFF." };

        int secs = Math.Clamp(durationSec ?? cfg.LocalMicCaptureSeconds, 2, 12);
        if (WaveIn.DeviceCount <= 0)
            return new { ok = false, message = "No Windows capture microphone detected — check Audio & Mic or use Mobile Remote mic." };

        StopSpeaking();

        string tmpDir = Path.Combine(Path.GetTempPath(), "UCC-Voice");
        Directory.CreateDirectory(tmpDir);
        string wavPath = Path.Combine(tmpDir, $"ucc_mic_{Guid.NewGuid():N}.wav");
        try
        {
            using (var waveIn = new WaveIn { WaveFormat = new WaveFormat(16000, 16, 1) })
            using (var writer = new WaveFileWriter(wavPath, waveIn.WaveFormat))
            {
                var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                waveIn.DataAvailable += (_, e) => { try { writer.Write(e.Buffer, 0, e.BytesRecorded); } catch { } };
                waveIn.RecordingStopped += (_, _) => tcs.TrySetResult(true);
                waveIn.StartRecording();
                try { await Task.Delay(TimeSpan.FromSeconds(secs), ct); } catch (OperationCanceledException) { }
                waveIn.StopRecording();
                await Task.WhenAny(tcs.Task, Task.Delay(1500));
            }

            var (okStt, transcript, sttEngineUsed, errMsg) = await TranscribeWavFileAsync(wavPath, cfg.VoiceLanguage, autoBootstrapWhisper: true, ct);
            if (!okStt || string.IsNullOrWhiteSpace(transcript))
            {
                return new
                {
                    ok = false,
                    sttEngineUsed,
                    capturedSeconds = secs,
                    message = errMsg
                };
            }

            var cmdRes = await ExecuteVoiceCommandAsync(transcript, speakReply, ct);
            return new
            {
                ok = cmdRes.Ok,
                sttEngineUsed,
                capturedSeconds = secs,
                transcript = cmdRes.Transcript,
                route = cmdRes.Route,
                actionTaken = cmdRes.ActionTaken,
                replyText = cmdRes.ReplyText,
                spokeAloud = cmdRes.SpokeAloud,
                message = $"[{sttEngineUsed}] \"{cmdRes.Transcript}\" -> {cmdRes.ReplyText}"
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Local mic capture failed: {ex.Message}" };
        }
        finally
        {
            try { if (File.Exists(wavPath)) File.Delete(wavPath); } catch { }
        }
    }

    // =========================================================================
    // 3. AWAY-FROM-PC RIG ALERTS (DISCORD + OPTIONAL TWILIO + OFFLINE FALLBACK)
    // =========================================================================
    public bool ShouldTriggerRigAlert(string triggerKind, double? tempC = null)
    {
        MobileRemoteAndVoiceConfig cfg;
        lock (_lock) cfg = _cfg;
        if (!cfg.AlertsEnabled) return false;
        string kind = (triggerKind ?? "").Trim().ToLowerInvariant();
        bool allowed = kind switch
        {
            "download_complete" => cfg.AlertOnDownloadComplete,
            "game_update" => cfg.AlertOnGameUpdateComplete,
            "thermal_spike" => cfg.AlertOnThermalSpike && (tempC ?? 0) >= cfg.ThermalThresholdC,
            "watch_party_invite" or "friend_online" => cfg.AlertOnWatchPartyInvite,
            "freebie_drop" => true,
            _ => true
        };
        if (!allowed) return false;

        int cooldown = Math.Clamp(cfg.AlertCooldownSec, 15, 3600);
        if (_lastAlertUtcByCategory.TryGetValue(kind, out var prev) && (DateTime.UtcNow - prev).TotalSeconds < cooldown)
            return false;
        return true;
    }

    public async Task<object> NotifyRigEventAsync(string triggerKind, string title, string message, double? tempC = null, CancellationToken ct = default)
    {
        if (!ShouldTriggerRigAlert(triggerKind, tempC))
            return new { ok = true, skipped = true };
        _lastAlertUtcByCategory[(triggerKind ?? "event").Trim().ToLowerInvariant()] = DateTime.UtcNow;
        return await SendAlertAsync(triggerKind, title, message, testMode: false, ct);
    }

    public async Task<object> SendAlertAsync(string category, string title, string message, bool testMode = false, CancellationToken ct = default, string? channelOnly = null)
    {
        MobileRemoteAndVoiceConfig cfg;
        lock (_lock) cfg = _cfg;
        if ((!cfg.AlertsEnabled || AutoOptimizerAndNotificationsService.IsGlobalSilenceActiveStatic) && !testMode)
            return new { ok = true, skipped = true, message = "Away-From-PC alerts are toggled OFF or silenced." };

        string ch = (channelOnly ?? "all").Trim().ToLowerInvariant();
        bool wantToast = ch is "all" or "toast" or "local";
        bool wantDiscord = ch is "all" or "discord";
        bool wantTwilio = ch is "all" or "twilio" or "sms";

        var delivered = new List<string>();
        var failed = new List<string>();

        // 1) Local Offline Fallback (fires real local toast whenever LocalToastFallback is ON — even on live events!)
        if (wantToast && (cfg.LocalToastFallback || testMode))
        {
            delivered.Add("local_log_and_toast");
            _runner.Log("Rig Alert", $"[{category}] {title}: {message}");
            if (_achPopups != null && (cfg.LocalToastFallback || testMode))
            {
                try { _ = await _achPopups.TriggerTestPopupAsync("ALERT", $"{title}: {message}"); } catch { }
            }
        }

        // 2) Discord Webhook (100% Free)
        if (wantDiscord && (cfg.DiscordWebhookEnabled || ch == "discord") && !string.IsNullOrWhiteSpace(cfg.DiscordWebhookUrl))
        {
            try
            {
                var payload = new
                {
                    username = "Ultimate Control Center",
                    embeds = new[]
                    {
                        new
                        {
                            title = $"[{category.ToUpperInvariant()}] {title}",
                            description = message,
                            color = category.Contains("thermal", StringComparison.OrdinalIgnoreCase) ? 15158332 : 3447003,
                            footer = new { text = $"Rig: {Environment.MachineName} • {DateTime.Now:HH:mm:ss}" }
                        }
                    }
                };
                using var req = new HttpRequestMessage(HttpMethod.Post, cfg.DiscordWebhookUrl.Trim())
                {
                    Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
                };
                using var resp = await SharedHttp.SendAsync(req, ct);
                if (resp.IsSuccessStatusCode) delivered.Add("discord_webhook");
                else failed.Add($"discord_webhook: HTTP {(int)resp.StatusCode}");
            }
            catch (Exception ex)
            {
                failed.Add($"discord_webhook: {ex.Message}");
            }
        }
        else if (ch == "discord")
        {
            failed.Add("discord_webhook: Enter a Discord Webhook URL first.");
        }

        // 3) Optional Twilio SMS (auto-skips cleanly if unconfigured or out of credits!)
        if (wantTwilio
            && (cfg.TwilioEnabled || ch is "twilio" or "sms")
            && !string.IsNullOrWhiteSpace(cfg.TwilioAccountSid)
            && !string.IsNullOrWhiteSpace(cfg.TwilioAuthToken)
            && !string.IsNullOrWhiteSpace(cfg.TwilioFromNumber)
            && !string.IsNullOrWhiteSpace(cfg.TwilioToNumber))
        {
            try
            {
                string url = $"https://api.twilio.com/2010-04-01/Accounts/{cfg.TwilioAccountSid.Trim()}/Messages.json";
                using var req = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["From"] = cfg.TwilioFromNumber.Trim(),
                        ["To"] = cfg.TwilioToNumber.Trim(),
                        ["Body"] = $"[UCC {title}] {message}"
                    })
                };
                string auth = Convert.ToBase64String(Encoding.ASCII.GetBytes($"{cfg.TwilioAccountSid.Trim()}:{cfg.TwilioAuthToken.Trim()}"));
                req.Headers.Authorization = new AuthenticationHeaderValue("Basic", auth);
                using var resp = await SharedHttp.SendAsync(req, ct);
                if (resp.IsSuccessStatusCode) delivered.Add("twilio_sms");
                else failed.Add($"twilio_sms: HTTP {(int)resp.StatusCode}");
            }
            catch (Exception ex)
            {
                failed.Add($"twilio_sms: {ex.Message}");
            }
        }
        else if (ch is "twilio" or "sms")
        {
            failed.Add("twilio_sms: Fill Account SID, Auth Token, From & To numbers first.");
        }

        var entry = new AlertHistoryEntry(
            Guid.NewGuid().ToString("N")[..10],
            DateTime.Now.ToString("HH:mm:ss"),
            category,
            title,
            message,
            delivered,
            failed);
        _alertHistory.Enqueue(entry);
        while (_alertHistory.Count > 30) _alertHistory.TryDequeue(out _);

        return new
        {
            ok = delivered.Count > 0,
            delivered,
            failed,
            message = $"Delivered via: {string.Join(", ", delivered)}{(failed.Count > 0 ? $" | Fallback skipped: {string.Join("; ", failed)}" : "")}"
        };
    }

    // =========================================================================
    // 4. OLED DARK PROGRESSIVE WEB APP HTML & MANIFEST FOR ROG PHONE 6 / PHONES
    // =========================================================================
    public static string BuildMobileManifestJson() => JsonSerializer.Serialize(new
    {
        name = "Ultimate Control Center Remote",
        short_name = "UCC Remote",
        start_url = "/remote",
        display = "standalone",
        background_color = "#05070d",
        theme_color = "#0ea5e9",
        description = "Couch Remote, Voice Copilot & Live Second-Screen Telemetry Deck for Ultimate Control Center"
    });

    public int GetTelemetryRefreshMs() { lock (_lock) return Math.Clamp(_cfg.TelemetryRefreshMs, 750, 10000); }

    public static string BuildMobileRemoteHtml(string pinHint, int refreshMs = 1500) => MobileRemoteHtmlTemplate.Replace("{{REFRESH_MS}}", Math.Clamp(refreshMs, 750, 10000).ToString());

    private const string MobileRemoteHtmlTemplate = """
<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width,initial-scale=1,maximum-scale=1,user-scalable=no" />
<meta name="theme-color" content="#05070d" />
<link rel="manifest" href="/remote/manifest.webmanifest" />
<title>UCC Couch Remote & Telemetry Deck</title>
<style>
  :root { color-scheme: dark; }
  * { box-sizing: border-box; -webkit-tap-highlight-color: transparent; }
  body { margin:0; padding:14px; font-family: system-ui, -apple-system, Segoe UI, Roboto, sans-serif; background:#05070d; color:#f1f5f9; }
  .top { display:flex; justify-content:space-between; align-items:center; margin-bottom:12px; }
  .title { font-size:18px; font-weight:800; letter-spacing:-.02em; color:#38bdf8; }
  .pill { font-size:11px; padding:4px 9px; border-radius:999px; background:#0f172a; border:1px solid #1e293b; color:#94a3b8; }
  .pill.live { border-color:#10b981; color:#6ee7b7; }
  .card { background:#0c1220; border:1px solid #1e293b; border-radius:16px; padding:13px; margin-bottom:12px; }
  .card h2 { margin:0 0 10px; font-size:12px; text-transform:uppercase; letter-spacing:.08em; color:#94a3b8; }
  .metrics { display:grid; grid-template-columns:repeat(3,1fr); gap:8px; }
  .m { background:#111a2e; border-radius:12px; padding:10px 8px; text-align:center; border:1px solid #1e293b; }
  .m .v { font-size:20px; font-weight:800; color:#38bdf8; }
  .m .l { font-size:10.5px; color:#94a3b8; margin-top:2px; }
  .grid2 { display:grid; grid-template-columns:repeat(2,1fr); gap:8px; }
  .grid3 { display:grid; grid-template-columns:repeat(3,1fr); gap:8px; }
  button { border:none; border-radius:12px; padding:13px 10px; font-size:13px; font-weight:700; color:#f8fafc; background:#1e293b; cursor:pointer; }
  button:active { transform:scale(0.97); }
  .b-cyan { background:#0369a1; } .b-emerald { background:#047857; } .b-pink { background:#be185d; }
  .b-amber { background:#b45309; } .b-purple { background:#6d28d9; } .b-red { background:#b91c1c; }
  .voice-row { display:flex; gap:8px; }
  input { flex:1; background:#090e1a; color:#f8fafc; border:1px solid #334155; border-radius:12px; padding:11px 12px; font-size:14px; }
  #toast { position:fixed; bottom:16px; left:14px; right:14px; background:#0f172a; border:1px solid #38bdf8; color:#e0f2fe; padding:11px 14px; border-radius:12px; font-size:13px; display:none; z-index:99; }
</style>
</head>
<body>
  <div class="top">
    <div class="title">UCC Couch Remote</div>
    <div id="statusPill" class="pill">Connecting…</div>
  </div>

  <div class="card">
    <h2>Live Rig Telemetry Deck</h2>
    <div class="metrics">
      <div class="m"><div class="v" id="mFps">--</div><div class="l">FPS / 1% Low</div></div>
      <div class="m"><div class="v" id="mGpu">--°C</div><div class="l">GPU / Hot</div></div>
      <div class="m"><div class="v" id="mPwr">--W</div><div class="l">GPU Power</div></div>
      <div class="m"><div class="v" id="mCpu">--%</div><div class="l">CPU Load</div></div>
      <div class="m"><div class="v" id="mVram">-- GB</div><div class="l">VRAM Used</div></div>
      <div class="m"><div class="v" id="mProf">--</div><div class="l">GPU Profile</div></div>
    </div>
    <div style="margin-top:8px;font-size:12px;color:#94a3b8;text-align:center;" id="mApp">Desktop Ready</div>
  </div>

  <div class="card">
    <h2>Hands-Free Voice / Quick Command</h2>
    <div class="voice-row">
      <select id="voiceLang" style="background:#090e1a;color:#f8fafc;border:1px solid #334155;border-radius:12px;padding:10px 8px;font-size:13px;">
        <option value="tr-TR">TR</option>
        <option value="de-DE">DE</option>
        <option value="en-US" selected>EN</option>
      </select>
      <input id="voiceInput" placeholder="Speak or type (TR / DE / EN)..." />
      <button class="b-purple" onclick="startMic()">Mic</button>
      <button class="b-cyan" onclick="sendVoice()">Go</button>
    </div>
  </div>

  <div class="card">
    <h2>Display, OLED TV & Scenes</h2>
    <div class="grid2">
      <button class="b-cyan" onclick="act('display','Toggle')">Smart Toggle Display</button>
      <button class="b-emerald" onclick="act('tv_power','on')">LG TV Power ON</button>
      <button class="b-amber" onclick="act('display','Desk')">Desk Monitor Only</button>
      <button class="b-pink" onclick="act('display','TV')">Couch TV Only</button>
      <button class="b-purple" onclick="act('scene','movie_night')">Scene: Movie Night</button>
      <button class="b-red" onclick="act('tv_power','off')">LG TV Power OFF</button>
    </div>
  </div>

  <div class="card">
    <h2>GPU, Audio, Overlay & Capture</h2>
    <div class="grid3">
      <button class="b-emerald" onclick="act('gpu_profile','Quiet')">GPU Quiet</button>
      <button class="b-amber" onclick="act('gpu_profile','Tuned')">GPU Tuned</button>
      <button class="b-cyan" onclick="act('overlay_toggle','')">FPS HUD</button>
      <button class="b-red" onclick="act('mic_mute','')">Mic Mute</button>
      <button class="b-purple" onclick="act('replay_clip','')">Save Clip</button>
      <button class="b-pink" onclick="act('screenshot','')">Screenshot</button>
    </div>
  </div>

  <div id="toast"></div>
<script>
const params = new URLSearchParams(location.search);
let PIN = params.get('pin') || localStorage.getItem('ucc_remote_pin') || '';
if (PIN) localStorage.setItem('ucc_remote_pin', PIN);
const toastEl = document.getElementById('toast');
function showToast(msg) {
  toastEl.textContent = msg; toastEl.style.display = 'block';
  clearTimeout(window.__t); window.__t = setTimeout(() => toastEl.style.display = 'none', 3200);
}
async function poll() {
  try {
    const r = await fetch('/remote/api/telemetry?pin=' + encodeURIComponent(PIN));
    if (r.status === 401) {
      document.getElementById('statusPill').textContent = 'PIN Required';
      if (!window.__prompted) { window.__prompted = true; const p = prompt('Enter UCC Remote PIN:'); if (p) { PIN = p.trim(); localStorage.setItem('ucc_remote_pin', PIN); } }
      return;
    }
    const d = await r.json();
    if (!d.ok) return;
    document.getElementById('statusPill').textContent = 'LIVE • ' + d.timestamp;
    document.getElementById('statusPill').className = 'pill live';
    document.getElementById('mFps').textContent = d.isGameActive ? (d.fps + '/' + d.onePctLow) : 'IDLE';
    document.getElementById('mGpu').textContent = d.gpuTempC + '°/' + d.gpuHotspotC + '°';
    document.getElementById('mPwr').textContent = d.gpuPowerW + 'W';
    document.getElementById('mCpu').textContent = d.cpuUtilPct + '%';
    document.getElementById('mVram').textContent = d.vramUsedGb + 'G';
    document.getElementById('mProf').textContent = d.gpuProfile;
    document.getElementById('mApp').textContent = d.activeApp || 'Desktop';
  } catch { document.getElementById('statusPill').textContent = 'Reconnecting…'; }
}
async function act(action, value) {
  try {
    const r = await fetch('/remote/api/action?pin=' + encodeURIComponent(PIN), {
      method:'POST', headers:{'Content-Type':'application/json'}, body:JSON.stringify({action, value})
    });
    const d = await r.json();
    showToast(d.replyText || d.message || (d.ok ? 'Done!' : 'Failed'));
    poll();
  } catch (e) { showToast('Error: ' + e.message); }
}
function sendVoice() {
  const inp = document.getElementById('voiceInput');
  if (!inp.value.trim()) return;
  act('voice', inp.value.trim());
  inp.value = '';
}
function startMic() {
  const SR = window.SpeechRecognition || window.webkitSpeechRecognition;
  if (!SR) { showToast('Type your command or use Chrome/Android mic keyboard.'); return; }
  const rec = new SR();
  rec.lang = document.getElementById('voiceLang')?.value || navigator.language || 'en-US';
  rec.onresult = (e) => { const t = e.results[0][0].transcript; document.getElementById('voiceInput').value = t; act('voice', t); };
  rec.onerror = () => showToast('Mic listening cancelled.');
  showToast('Listening (' + rec.lang + ')...'); rec.start();
}
poll(); setInterval(poll, {{REFRESH_MS}});
</script>
</body>
</html>
""";
}
