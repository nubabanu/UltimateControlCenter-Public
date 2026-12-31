using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace UltimateControlCenter.Services;

public sealed class DiscoveredSmartTvDevice
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Brand { get; set; } = "dlna_renderer"; // lg_webos | samsung_tizen | roku_ecp | sony_bravia | google_cast | dlna_renderer
    public string Manufacturer { get; set; } = "";
    public string Model { get; set; } = "";
    public string Ip { get; set; } = "";
    public string Mac { get; set; } = "";
    public string AvTransportUrl { get; set; } = "";
    public string RenderingControlUrl { get; set; } = "";
    public string LocationXmlUrl { get; set; } = "";
    public string AuthToken { get; set; } = "";   // LG client-key or Samsung remote token
    public string SonyPsk { get; set; } = "";     // Optional Sony Bravia Pre-Shared Key (e.g. 0000)
    public bool Paired { get; set; }
    public bool SupportsDlnaPush => !string.IsNullOrWhiteSpace(AvTransportUrl);
    public bool SupportsLanPower => Brand is "lg_webos" or "samsung_tizen" or "roku_ecp" or "sony_bravia";
    public string LastSeen { get; set; } = "";
}

public sealed class UniversalSmartTvPersistentConfig
{
    public string ActiveTvId { get; set; } = "";
    public bool AutoPowerOffOnDeskSwitch { get; set; } = true;
    public bool AutoWakeOnTvSwitch { get; set; } = true;
    public bool StopCastOnDeskSwitch { get; set; } = true;
    public bool WirelessServerEnabled { get; set; } = false;
    public bool WirelessStartupChosen { get; set; }
    public int WirelessServerPort { get; set; } = 56470;
    public bool RequirePinForBrowserPortal { get; set; } = false;
    public string BrowserPortalPin { get; set; } = "2480";
    public bool AutoTranscodeInBrowser { get; set; } = true;
    public List<DiscoveredSmartTvDevice> Devices { get; set; } = new();
}

public sealed class UniversalSmartTvAndCastService : IDisposable
{
    internal object ShareSummary()
    {
        lock(_lock)return new {name="TV sharing",running=_lanApp!=null && _boundPort>0,
            port=_boundPort>0?_boundPort:_cfg.WirelessServerPort,atStart=_cfg.WirelessStartupChosen && _cfg.WirelessServerEnabled};
    }
    public static UniversalSmartTvAndCastService? SharedInstance { get; private set; }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly HttpClient LanHttp = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(3),
        ConnectTimeout = TimeSpan.FromMilliseconds(1200)
    })
    {
        Timeout = TimeSpan.FromSeconds(5)
    };

    private readonly ProcessRunner _runner;
    private readonly CinemaAndSystemService _cinema;
    private readonly TvSeriesService _tvSeries;
    private readonly CollectionsAndMusicDlService _music;
    private readonly Lock _lock = new();
    private readonly string _cfgPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "universal-smart-tv.json");
    private UniversalSmartTvPersistentConfig _cfg = new();

    private readonly SharingGate _lanGate=new();
    private volatile WebApplication? _lanApp;
    private int _boundPort;
    private volatile string _lanError = "";
    private string _activeCastTitle = "";
    private string _activeCastTvName = "";
    private readonly ConcurrentDictionary<string, (string FilePath, string Title, string Kind, DateTime ExpiresUtc)> _mediaTokens = new(StringComparer.OrdinalIgnoreCase);

    public UniversalSmartTvAndCastService(
        ProcessRunner runner,
        CinemaAndSystemService cinema,
        TvSeriesService tvSeries,
        CollectionsAndMusicDlService music)
    {
        _runner = runner;
        _cinema = cinema;
        _tvSeries = tvSeries;
        _music = music;
        LoadConfig();
        SharedInstance = this;

        if (!PcProfileManager.LocalOnly && _cfg.WirelessStartupChosen && _cfg.WirelessServerEnabled)
        {
            _ = Task.Run(async () =>
            {
                try { await _lanGate.ChangeAsync(StartLanStreamServerAsync,startup:true); } catch { }
            });
        }
    }

    private void LoadConfig()
    {
        lock (_lock)
        {
            try
            {
                if (File.Exists(_cfgPath))
                {
                    var loaded = JsonSerializer.Deserialize<UniversalSmartTvPersistentConfig>(File.ReadAllText(_cfgPath), JsonOpts);
                    if (loaded != null)
                    {
                        loaded.Devices ??= new();
                        if (string.IsNullOrWhiteSpace(loaded.BrowserPortalPin))
                            loaded.BrowserPortalPin = "2480";
                        if (loaded.WirelessServerPort is < 1024 or > 65500)
                            loaded.WirelessServerPort = 56470;
                        // Older builds saved "on" during a single cast. Only
                        // resume a listener after a deliberate startup choice.
                        if (!loaded.WirelessStartupChosen) loaded.WirelessServerEnabled=false;
                        _cfg = loaded;
                    }
                }
            }
            catch { _cfg = new(); }

            // Automatically import paired LGTV Companion TV if present so LG owners see their TV immediately
            ImportPairedLgCompanionDeviceLocked();
        }
    }

    private void SaveConfigLocked()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_cfgPath)!);
            File.WriteAllText(_cfgPath, JsonSerializer.Serialize(_cfg, JsonOpts), new UTF8Encoding(false));
        }
        catch { }
    }

    private void ImportPairedLgCompanionDeviceLocked()
    {
        if (PcProfileManager.PortableIsolatedMode) return;
        var lg = NativeDisplaySwitchHelper.ReadLgTvConfig();
        if (string.IsNullOrWhiteSpace(lg.Ip) && string.IsNullOrWhiteSpace(lg.Mac)) return;

        var existing = _cfg.Devices.FirstOrDefault(d =>
            (!string.IsNullOrWhiteSpace(lg.Mac) && string.Equals(d.Mac, lg.Mac, StringComparison.OrdinalIgnoreCase))
            || (!string.IsNullOrWhiteSpace(lg.Ip) && string.Equals(d.Ip, lg.Ip, StringComparison.OrdinalIgnoreCase) && d.Brand == "lg_webos"));

        if (existing == null)
        {
            existing = new DiscoveredSmartTvDevice
            {
                Id = "tv_lg_" + Regex.Replace(string.IsNullOrWhiteSpace(lg.Mac) ? lg.Ip : lg.Mac, "[^A-Za-z0-9]", "").ToLowerInvariant(),
                Name = string.IsNullOrWhiteSpace(lg.TvName) ? "LG webOS Smart TV" : lg.TvName,
                Brand = "lg_webos",
                Manufacturer = "LG Electronics",
                Model = lg.TvName ?? "webOS TV",
                Ip = lg.Ip,
                Mac = lg.Mac,
                AuthToken = lg.SessionKey,
                Paired = lg.HasKey,
                LastSeen = DateTime.Now.ToString("yyyy-MM-dd HH:mm")
            };
            _cfg.Devices.Add(existing);
        }
        else
        {
            if (lg.HasKey && string.IsNullOrWhiteSpace(existing.AuthToken))
            {
                existing.AuthToken = lg.SessionKey;
                existing.Paired = true;
            }
            if (!string.IsNullOrWhiteSpace(lg.Ip) && string.IsNullOrWhiteSpace(existing.Ip))
                existing.Ip = lg.Ip;
            if (!string.IsNullOrWhiteSpace(lg.Mac) && string.IsNullOrWhiteSpace(existing.Mac))
                existing.Mac = lg.Mac;
        }

        if (string.IsNullOrWhiteSpace(_cfg.ActiveTvId) && _cfg.Devices.Count > 0)
            _cfg.ActiveTvId = _cfg.Devices[0].Id;
    }

    public DiscoveredSmartTvDevice? GetActiveTv()
    {
        lock (_lock)
        {
            ImportPairedLgCompanionDeviceLocked();
            var match = _cfg.Devices.FirstOrDefault(d => string.Equals(d.Id, _cfg.ActiveTvId, StringComparison.OrdinalIgnoreCase));
            return match ?? _cfg.Devices.FirstOrDefault();
        }
    }

    public object GetStateSnapshot()
    {
        string lanIp = PcProfileManager.DetectLanIp();
        lock (_lock)
        {
            ImportPairedLgCompanionDeviceLocked();
            int port = _boundPort > 0 ? _boundPort : _cfg.WirelessServerPort;
            string portalUrl = $"http://{lanIp}:{port}/tv";
            string urlWithPin = _cfg.RequirePinForBrowserPortal && !string.IsNullOrWhiteSpace(_cfg.BrowserPortalPin)
                ? $"{portalUrl}?pin={Uri.EscapeDataString(_cfg.BrowserPortalPin)}"
                : portalUrl;

            return new
            {
                ok = true,
                lanIp,
                activeTvId = _cfg.ActiveTvId,
                autoPowerOffOnDeskSwitch = _cfg.AutoPowerOffOnDeskSwitch,
                autoWakeOnTvSwitch = _cfg.AutoWakeOnTvSwitch,
                stopCastOnDeskSwitch = _cfg.StopCastOnDeskSwitch,
                wirelessServerEnabled = _cfg.WirelessServerEnabled,
                wirelessServerRunning = _lanApp != null,
                wirelessServerPort = port,
                wirelessServerError = _lanError,
                requirePinForBrowserPortal = _cfg.RequirePinForBrowserPortal,
                browserPortalPin = _cfg.BrowserPortalPin,
                autoTranscodeInBrowser = _cfg.AutoTranscodeInBrowser,
                portalUrl,
                portalLaunchUrl = urlWithPin,
                portalQrSvg = QrSvgGenerator.GenerateSvg(urlWithPin, 4, 2),
                activeCastTitle = _activeCastTitle,
                activeCastTvName = _activeCastTvName,
                devices = _cfg.Devices.Select(SanitizeDeviceForUi).ToList()
            };
        }
    }

    private static object SanitizeDeviceForUi(DiscoveredSmartTvDevice d) => new
    {
        d.Id,
        d.Name,
        d.Brand,
        brandLabel = FormatBrandLabel(d.Brand),
        d.Manufacturer,
        d.Model,
        d.Ip,
        d.Mac,
        d.Paired,
        hasToken = !string.IsNullOrWhiteSpace(d.AuthToken),
        hasSonyPsk = !string.IsNullOrWhiteSpace(d.SonyPsk),
        d.SupportsDlnaPush,
        d.SupportsLanPower,
        d.LastSeen
    };

    public static string FormatBrandLabel(string? brand) => (brand ?? "").ToLowerInvariant() switch
    {
        "lg_webos" => "LG webOS Smart TV",
        "samsung_tizen" => "Samsung Tizen Smart TV",
        "roku_ecp" => "Roku TV (TCL / Hisense / Roku)",
        "sony_bravia" => "Sony Bravia Smart TV",
        "google_cast" => "Android TV / Google TV",
        _ => "UPnP / DLNA Smart TV"
    };

    // =========================================================================
    // 1. MULTI-BRAND WI-FI / LAN AUTO-DISCOVERY (SSDP + UNICAST SMART TV PORTS)
    // =========================================================================
    public async Task<object> DiscoverSmartTvsAsync()
    {
        if (PcProfileManager.LocalOnly) return new { ok=false, message="TV discovery is off in local-only sessions." };
        var foundByIp = new ConcurrentDictionary<string, DiscoveredSmartTvDevice>(StringComparer.OrdinalIgnoreCase);

        // A) SSDP Multicast M-SEARCH across active RFC1918 NICs
        var localIps = GetPrivateLanUnicastAddresses();
        var ssdpLocations = new ConcurrentDictionary<string, (string Ip, string Location, string Server, string St)>(StringComparer.OrdinalIgnoreCase);

        var ssdpTasks = localIps.Select(async localIp =>
        {
            try
            {
                using var udp = new UdpClient(new IPEndPoint(localIp, 0));
                var mcast = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);
                foreach (var st in new[] { "urn:schemas-upnp-org:device:MediaRenderer:1", "roku:ecp", "ssdp:all" })
                {
                    string req = $"M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 1\r\nST: {st}\r\n\r\n";
                    byte[] bytes = Encoding.ASCII.GetBytes(req);
                    await udp.SendAsync(bytes, bytes.Length, mcast);
                }

                using var cts = new CancellationTokenSource(1350);
                while (!cts.IsCancellationRequested)
                {
                    var recv = await udp.ReceiveAsync(cts.Token);
                    string txt = Encoding.UTF8.GetString(recv.Buffer);
                    string ip = recv.RemoteEndPoint.Address.ToString();
                    string loc = MatchHeader(txt, "LOCATION");
                    string srv = MatchHeader(txt, "SERVER");
                    string stHdr = MatchHeader(txt, "ST");
                    if (!string.IsNullOrWhiteSpace(loc))
                        ssdpLocations[loc] = (ip, loc, srv, stHdr);
                }
            }
            catch { }
        });
        await Task.WhenAll(ssdpTasks);

        // Parse UPnP / Roku XML descriptors discovered via SSDP
        foreach (var kv in ssdpLocations.Values)
        {
            try
            {
                string xml = await LanHttp.GetStringAsync(kv.Location);
                var parsed = ParseUpnpDeviceXml(xml, kv.Ip, kv.Location);
                if (parsed != null)
                {
                    MergeDiscoveredDevice(foundByIp, parsed);
                }
            }
            catch { }
        }

        // B) Fast Unicast Port Sweep on /24 (works even when router blocks multicast SSDP between Wi-Fi & Ethernet!)
        var prefixes = localIps
            .Select(ip => Regex.Match(ip.ToString(), @"^(\d+\.\d+\.\d+\.)"))
            .Where(m => m.Success)
            .Select(m => m.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var localIpSet = new HashSet<string>(localIps.Select(x => x.ToString()), StringComparer.Ordinal);
        foreach (var pfx in prefixes)
        {
            using var gate = new SemaphoreSlim(64, 64);
            var hostTasks = Enumerable.Range(2, 253).Select(async host =>
            {
                string ip = pfx + host;
                if (localIpSet.Contains(ip)) return;
                await gate.WaitAsync();
                try
                {
                    // Probe LG (3001/3000), Samsung (8001/8002), Roku (8060), Android TV / Cast (8008)
                    var pLg = ProbeTcpAnyAsync(ip, new[] { 3001, 3000 }, 280);
                    var pSam = ProbeTcpAnyAsync(ip, new[] { 8001, 8002 }, 280);
                    var pRoku = ProbeTcpAnyAsync(ip, new[] { 8060 }, 260);
                    var pCast = ProbeTcpAnyAsync(ip, new[] { 8008 }, 260);
                    await Task.WhenAll(pLg, pSam, pRoku, pCast);

                    if (await pLg)
                    {
                        MergeDiscoveredDevice(foundByIp, new DiscoveredSmartTvDevice
                        {
                            Ip = ip,
                            Brand = "lg_webos",
                            Name = $"LG webOS TV ({ip})",
                            Manufacturer = "LG Electronics",
                            Model = "LG webOS Smart TV"
                        });
                    }
                    if (await pSam)
                    {
                        var sam = await TryFetchSamsungDeviceInfoAsync(ip);
                        MergeDiscoveredDevice(foundByIp, sam ?? new DiscoveredSmartTvDevice
                        {
                            Ip = ip,
                            Brand = "samsung_tizen",
                            Name = $"Samsung Smart TV ({ip})",
                            Manufacturer = "Samsung",
                            Model = "Tizen Smart TV"
                        });
                    }
                    if (await pRoku)
                    {
                        var roku = await TryFetchRokuDeviceInfoAsync(ip);
                        if (roku != null) MergeDiscoveredDevice(foundByIp, roku);
                    }
                    if (await pCast && !foundByIp.ContainsKey(ip))
                    {
                        var sony = await TryFetchSonyBraviaInfoAsync(ip);
                        MergeDiscoveredDevice(foundByIp, sony ?? new DiscoveredSmartTvDevice
                        {
                            Ip = ip,
                            Brand = "google_cast",
                            Name = $"Android / Google TV ({ip})",
                            Manufacturer = "Google Cast / Android TV",
                            Model = "Smart TV"
                        });
                    }
                }
                finally
                {
                    gate.Release();
                }
            });
            await Task.WhenAll(hostTasks);
        }

        // Resolve MAC addresses from Windows ARP cache for Wake-on-LAN!
        var arpMap = ReadArpIpToMacTable();
        int newlyAdded = 0;
        lock (_lock)
        {
            foreach (var d in foundByIp.Values)
            {
                if (string.IsNullOrWhiteSpace(d.Mac) && arpMap.TryGetValue(d.Ip, out var arpMac))
                    d.Mac = arpMac;
                d.LastSeen = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                string stableKey = !string.IsNullOrWhiteSpace(d.Mac)
                    ? Regex.Replace(d.Mac, "[^A-Za-z0-9]", "").ToLowerInvariant()
                    : Regex.Replace(d.Ip, "[^A-Za-z0-9]", "_");
                d.Id = $"tv_{d.Brand}_{stableKey}";

                var existing = _cfg.Devices.FirstOrDefault(x =>
                    (!string.IsNullOrWhiteSpace(d.Mac) && string.Equals(x.Mac, d.Mac, StringComparison.OrdinalIgnoreCase))
                    || string.Equals(x.Ip, d.Ip, StringComparison.OrdinalIgnoreCase));

                if (existing == null)
                {
                    if (d.Brand == "roku_ecp" || d.SupportsDlnaPush) d.Paired = true;
                    _cfg.Devices.Add(d);
                    newlyAdded++;
                }
                else
                {
                    existing.Ip = d.Ip;
                    if (!string.IsNullOrWhiteSpace(d.Mac)) existing.Mac = d.Mac;
                    if (!string.IsNullOrWhiteSpace(d.Name) && !d.Name.Contains(d.Ip, StringComparison.Ordinal))
                        existing.Name = d.Name;
                    if (!string.IsNullOrWhiteSpace(d.Manufacturer)) existing.Manufacturer = d.Manufacturer;
                    if (!string.IsNullOrWhiteSpace(d.Model)) existing.Model = d.Model;
                    if (d.Brand != "dlna_renderer") existing.Brand = d.Brand;
                    if (!string.IsNullOrWhiteSpace(d.AvTransportUrl)) existing.AvTransportUrl = d.AvTransportUrl;
                    if (!string.IsNullOrWhiteSpace(d.RenderingControlUrl)) existing.RenderingControlUrl = d.RenderingControlUrl;
                    if (!string.IsNullOrWhiteSpace(d.LocationXmlUrl)) existing.LocationXmlUrl = d.LocationXmlUrl;
                    existing.LastSeen = d.LastSeen;
                }
            }

            if (string.IsNullOrWhiteSpace(_cfg.ActiveTvId) && _cfg.Devices.Count > 0)
                _cfg.ActiveTvId = _cfg.Devices[0].Id;

            SaveConfigLocked();
        }

        string msg = foundByIp.Count > 0
            ? $"Discovered {foundByIp.Count} Smart TV / DLNA Renderer(s) on your Wi-Fi/LAN ({newlyAdded} new)!"
            : "No live Smart TV responded on Wi-Fi right now — make sure your TV is turned ON and connected to the same Wi-Fi/router, or add its IP manually below.";
        return new
        {
            ok = true,
            discoveredCount = foundByIp.Count,
            newlyAdded,
            message = msg,
            state = GetStateSnapshot()
        };
    }

    public static DiscoveredSmartTvDevice? ParseUpnpDeviceXml(string xml, string fallbackIp, string locationUrl)
    {
        if (string.IsNullOrWhiteSpace(xml)) return null;
        try
        {
            var doc = XDocument.Parse(xml);
            var dev = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "device");
            if (dev == null) return null;

            string friendly = dev.Elements().FirstOrDefault(e => e.Name.LocalName == "friendlyName")?.Value?.Trim() ?? "";
            string mfg = dev.Elements().FirstOrDefault(e => e.Name.LocalName == "manufacturer")?.Value?.Trim() ?? "";
            string model = dev.Elements().FirstOrDefault(e => e.Name.LocalName == "modelName")?.Value?.Trim() ?? "";
            string devType = dev.Elements().FirstOrDefault(e => e.Name.LocalName == "deviceType")?.Value?.Trim() ?? "";

            string avUrl = "";
            string rcUrl = "";
            var baseUri = Uri.TryCreate(locationUrl, UriKind.Absolute, out var lu) ? lu : null;

            foreach (var svc in doc.Descendants().Where(e => e.Name.LocalName == "service"))
            {
                string st = svc.Elements().FirstOrDefault(e => e.Name.LocalName == "serviceType")?.Value ?? "";
                string ctrl = svc.Elements().FirstOrDefault(e => e.Name.LocalName == "controlURL")?.Value?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(ctrl) || baseUri == null) continue;
                string fullCtrl = Uri.TryCreate(baseUri, ctrl, out var cu) ? cu.ToString() : "";
                if (st.Contains("AVTransport", StringComparison.OrdinalIgnoreCase))
                    avUrl = fullCtrl;
                else if (st.Contains("RenderingControl", StringComparison.OrdinalIgnoreCase))
                    rcUrl = fullCtrl;
            }

            string blob = $"{friendly} {mfg} {model} {devType}";
            bool isTvOrRenderer = !string.IsNullOrWhiteSpace(avUrl)
                || Regex.IsMatch(blob, @"(?i)(TV|webOS|Tizen|Samsung|LG|BRAVIA|Sony|Roku|Hisense|TCL|Philips|Vizio|MediaRenderer|Kodi|Panasonic)");
            if (!isTvOrRenderer) return null;

            // Ignore routers / gateways / Windows Media Player sharing services
            if (string.IsNullOrWhiteSpace(avUrl) && Regex.IsMatch(blob, @"(?i)(InternetGatewayDevice|WANDevice|Router|FRITZ!Box|Vodafone|Speedport)"))
                return null;

            string brand = ClassifySmartTvBrand(mfg, model, friendly, devType);
            string ip = baseUri?.Host ?? fallbackIp;
            return new DiscoveredSmartTvDevice
            {
                Ip = ip,
                Name = string.IsNullOrWhiteSpace(friendly) ? $"{mfg} {model}".Trim() : friendly,
                Brand = brand,
                Manufacturer = mfg,
                Model = model,
                AvTransportUrl = avUrl,
                RenderingControlUrl = rcUrl,
                LocationXmlUrl = locationUrl
            };
        }
        catch
        {
            return null;
        }
    }

    public static string ClassifySmartTvBrand(string? manufacturer, string? model, string? friendlyName, string? extra = null)
    {
        string blob = $"{manufacturer} {model} {friendlyName} {extra}";
        if (Regex.IsMatch(blob, @"(?i)(\bLG\b|webOS|OLED\d{2}|QNED|NanoCell)")) return "lg_webos";
        if (Regex.IsMatch(blob, @"(?i)(Samsung|Tizen)")) return "samsung_tizen";
        if (Regex.IsMatch(blob, @"(?i)(Roku)")) return "roku_ecp";
        if (Regex.IsMatch(blob, @"(?i)(Sony|BRAVIA)")) return "sony_bravia";
        if (Regex.IsMatch(blob, @"(?i)(Chromecast|Google\s*TV|Android\s*TV)")) return "google_cast";
        return "dlna_renderer";
    }

    private static void MergeDiscoveredDevice(ConcurrentDictionary<string, DiscoveredSmartTvDevice> map, DiscoveredSmartTvDevice incoming)
    {
        if (string.IsNullOrWhiteSpace(incoming.Ip)) return;
        map.AddOrUpdate(incoming.Ip, incoming, (_, prev) =>
        {
            if (prev.Brand == "dlna_renderer" && incoming.Brand != "dlna_renderer") prev.Brand = incoming.Brand;
            if ((string.IsNullOrWhiteSpace(prev.Name) || prev.Name.Contains(prev.Ip, StringComparison.Ordinal)) && !string.IsNullOrWhiteSpace(incoming.Name))
                prev.Name = incoming.Name;
            if (string.IsNullOrWhiteSpace(prev.Manufacturer) && !string.IsNullOrWhiteSpace(incoming.Manufacturer))
                prev.Manufacturer = incoming.Manufacturer;
            if (string.IsNullOrWhiteSpace(prev.Model) && !string.IsNullOrWhiteSpace(incoming.Model))
                prev.Model = incoming.Model;
            if (string.IsNullOrWhiteSpace(prev.Mac) && !string.IsNullOrWhiteSpace(incoming.Mac))
                prev.Mac = incoming.Mac;
            if (string.IsNullOrWhiteSpace(prev.AvTransportUrl) && !string.IsNullOrWhiteSpace(incoming.AvTransportUrl))
                prev.AvTransportUrl = incoming.AvTransportUrl;
            if (string.IsNullOrWhiteSpace(prev.RenderingControlUrl) && !string.IsNullOrWhiteSpace(incoming.RenderingControlUrl))
                prev.RenderingControlUrl = incoming.RenderingControlUrl;
            return prev;
        });
    }

    private static async Task<DiscoveredSmartTvDevice?> TryFetchSamsungDeviceInfoAsync(string ip)
    {
        try
        {
            string json = await LanHttp.GetStringAsync($"http://{ip}:8001/api/v2/");
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var dev = root.TryGetProperty("device", out var d) ? d : root;
            string name = dev.TryGetProperty("name", out var n) ? (n.GetString() ?? "") : "";
            string model = dev.TryGetProperty("modelName", out var m) ? (m.GetString() ?? "Samsung Tizen TV") : "Samsung Tizen TV";
            string mac = dev.TryGetProperty("wifiMac", out var wm) ? (wm.GetString() ?? "") : "";
            if (mac.Equals("none", StringComparison.OrdinalIgnoreCase)) mac = "";
            return new DiscoveredSmartTvDevice
            {
                Ip = ip,
                Brand = "samsung_tizen",
                Name = string.IsNullOrWhiteSpace(name) ? $"Samsung {model}" : WebUtility.HtmlDecode(name),
                Manufacturer = "Samsung",
                Model = model,
                Mac = mac
            };
        }
        catch { return null; }
    }

    private static async Task<DiscoveredSmartTvDevice?> TryFetchRokuDeviceInfoAsync(string ip)
    {
        try
        {
            string xml = await LanHttp.GetStringAsync($"http://{ip}:8060/query/device-info");
            var doc = XDocument.Parse(xml);
            string friendly = doc.Descendants("friendly-device-name").FirstOrDefault()?.Value?.Trim()
                ?? doc.Descendants("default-device-name").FirstOrDefault()?.Value?.Trim()
                ?? $"Roku TV ({ip})";
            string vendor = doc.Descendants("vendor-name").FirstOrDefault()?.Value?.Trim() ?? "Roku";
            string model = doc.Descendants("model-name").FirstOrDefault()?.Value?.Trim() ?? "Roku TV";
            string mac = doc.Descendants("wifi-mac").FirstOrDefault()?.Value?.Trim()
                ?? doc.Descendants("ethernet-mac").FirstOrDefault()?.Value?.Trim() ?? "";
            return new DiscoveredSmartTvDevice
            {
                Ip = ip,
                Brand = "roku_ecp",
                Name = friendly,
                Manufacturer = vendor,
                Model = model,
                Mac = mac,
                Paired = true
            };
        }
        catch { return null; }
    }

    private static async Task<DiscoveredSmartTvDevice?> TryFetchSonyBraviaInfoAsync(string ip)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, $"http://{ip}/sony/system")
            {
                Content = new StringContent("{\"method\":\"getSystemInformation\",\"id\":1,\"params\":[],\"version\":\"1.0\"}", Encoding.UTF8, "application/json")
            };
            using var resp = await LanHttp.SendAsync(req);
            if (!resp.IsSuccessStatusCode && (int)resp.StatusCode != 401 && (int)resp.StatusCode != 403) return null;
            string body = await resp.Content.ReadAsStringAsync();
            if (!body.Contains("result", StringComparison.OrdinalIgnoreCase) && !body.Contains("Illegal", StringComparison.OrdinalIgnoreCase) && (int)resp.StatusCode != 403)
                return null;
            string model = "BRAVIA Smart TV";
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.Array && r.GetArrayLength() > 0)
                {
                    if (r[0].TryGetProperty("model", out var mEl)) model = mEl.GetString() ?? model;
                }
            }
            catch { }
            return new DiscoveredSmartTvDevice
            {
                Ip = ip,
                Brand = "sony_bravia",
                Name = $"Sony {model}",
                Manufacturer = "Sony",
                Model = model
            };
        }
        catch { return null; }
    }

    // =========================================================================
    // 2. MANUAL ADD / SELECT / CONFIGURE & 1-CLICK MULTI-BRAND PAIRING
    // =========================================================================
    public object SaveSettingsOrDevice(JsonElement body)
    {
        lock (_lock)
        {
            if (body.TryGetProperty("activeTvId", out var idEl) && !string.IsNullOrWhiteSpace(idEl.GetString()))
                _cfg.ActiveTvId = idEl.GetString()!;
            if (body.TryGetProperty("autoPowerOffOnDeskSwitch", out var ap) && (ap.ValueKind == JsonValueKind.True || ap.ValueKind == JsonValueKind.False))
            {
                _cfg.AutoPowerOffOnDeskSwitch = ap.GetBoolean();
                PcProfileManager.Current.AutoPowerOffTvOnDeskSwitch = ap.GetBoolean();
                PcProfileManager.Save(PcProfileManager.Current);
            }
            if (body.TryGetProperty("autoWakeOnTvSwitch", out var aw) && (aw.ValueKind == JsonValueKind.True || aw.ValueKind == JsonValueKind.False))
                _cfg.AutoWakeOnTvSwitch = aw.GetBoolean();
            if (body.TryGetProperty("stopCastOnDeskSwitch", out var sc) && (sc.ValueKind == JsonValueKind.True || sc.ValueKind == JsonValueKind.False))
                _cfg.StopCastOnDeskSwitch = sc.GetBoolean();
            if (body.TryGetProperty("requirePinForBrowserPortal", out var rp) && (rp.ValueKind == JsonValueKind.True || rp.ValueKind == JsonValueKind.False))
                _cfg.RequirePinForBrowserPortal = rp.GetBoolean();
            if (body.TryGetProperty("browserPortalPin", out var pinEl) && !string.IsNullOrWhiteSpace(pinEl.GetString()))
                _cfg.BrowserPortalPin = Regex.Replace(pinEl.GetString()!, "[^0-9A-Za-z]", "");
            if (body.TryGetProperty("autoTranscodeInBrowser", out var at) && (at.ValueKind == JsonValueKind.True || at.ValueKind == JsonValueKind.False))
                _cfg.AutoTranscodeInBrowser = at.GetBoolean();

            if (body.TryGetProperty("manualIp", out var mip) && !string.IsNullOrWhiteSpace(mip.GetString()))
            {
                string ip = mip.GetString()!.Trim();
                string brand = body.TryGetProperty("manualBrand", out var mb) && !string.IsNullOrWhiteSpace(mb.GetString()) ? mb.GetString()! : "lg_webos";
                string name = body.TryGetProperty("manualName", out var mn) && !string.IsNullOrWhiteSpace(mn.GetString()) ? mn.GetString()! : $"{FormatBrandLabel(brand)} ({ip})";
                string mac = body.TryGetProperty("manualMac", out var mm) ? (mm.GetString() ?? "").Trim() : "";
                string psk = body.TryGetProperty("sonyPsk", out var sp) ? (sp.GetString() ?? "").Trim() : "";
                if (string.IsNullOrWhiteSpace(mac))
                {
                    var arp = ReadArpIpToMacTable();
                    if (arp.TryGetValue(ip, out var foundMac)) mac = foundMac;
                }
                string id = $"tv_{brand}_{Regex.Replace(string.IsNullOrWhiteSpace(mac) ? ip : mac, "[^A-Za-z0-9]", "").ToLowerInvariant()}";
                var existing = _cfg.Devices.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase) || string.Equals(d.Ip, ip, StringComparison.OrdinalIgnoreCase));
                if (existing == null)
                {
                    existing = new DiscoveredSmartTvDevice
                    {
                        Id = id,
                        Name = name,
                        Brand = brand,
                        Ip = ip,
                        Mac = mac,
                        SonyPsk = psk,
                        Paired = brand is "roku_ecp" or "dlna_renderer" || !string.IsNullOrWhiteSpace(psk),
                        LastSeen = DateTime.Now.ToString("yyyy-MM-dd HH:mm")
                    };
                    _cfg.Devices.Add(existing);
                }
                else
                {
                    existing.Name = name;
                    existing.Brand = brand;
                    existing.Ip = ip;
                    if (!string.IsNullOrWhiteSpace(mac)) existing.Mac = mac;
                    if (!string.IsNullOrWhiteSpace(psk)) { existing.SonyPsk = psk; existing.Paired = true; }
                }
                _cfg.ActiveTvId = existing.Id;
            }

            if (body.TryGetProperty("sonyPsk", out var pskUpdate) && !body.TryGetProperty("manualIp", out _))
            {
                var active = _cfg.Devices.FirstOrDefault(d => string.Equals(d.Id, _cfg.ActiveTvId, StringComparison.OrdinalIgnoreCase));
                if (active != null)
                {
                    active.SonyPsk = pskUpdate.GetString() ?? "";
                    if (!string.IsNullOrWhiteSpace(active.SonyPsk)) active.Paired = true;
                }
            }

            SaveConfigLocked();
        }
        return new { ok = true, message = "Saved Smart TV & Wireless Streaming preferences.", state = GetStateSnapshot() };
    }

    public async Task<object> PairSmartTvAsync(string? tvId = null)
    {
        var tv = ResolveTargetTv(tvId);
        if (tv == null)
            return new { ok = false, message = "No Smart TV selected — click 'Scan Wi-Fi for Smart TVs' or add your TV IP first." };

        switch (tv.Brand)
        {
            case "lg_webos":
            {
                string pairPacket = BuildLgWebOsPairingRequestPacket(tv.AuthToken);
                foreach (var wsUrl in new[] { $"wss://{tv.Ip}:3001/", $"ws://{tv.Ip}:3000/" })
                {
                    try
                    {
                        using var cts = new CancellationTokenSource(22000);
                        using var ws = new ClientWebSocket();
                        if (wsUrl.StartsWith("wss://", StringComparison.OrdinalIgnoreCase))
                            ws.Options.RemoteCertificateValidationCallback = (_, _, _, _) => true;
                        await ws.ConnectAsync(new Uri(wsUrl), cts.Token);
                        await ws.SendAsync(Encoding.UTF8.GetBytes(pairPacket), WebSocketMessageType.Text, true, cts.Token);

                        byte[] buf = new byte[8192];
                        while (ws.State == WebSocketState.Open && !cts.IsCancellationRequested)
                        {
                            var res = await ws.ReceiveAsync(buf, cts.Token);
                            if (res.MessageType == WebSocketMessageType.Close) break;
                            string msg = Encoding.UTF8.GetString(buf, 0, res.Count);
                            if (msg.Contains("\"registered\"", StringComparison.OrdinalIgnoreCase))
                            {
                                string newKey = tv.AuthToken;
                                try
                                {
                                    using var doc = JsonDocument.Parse(msg);
                                    if (doc.RootElement.TryGetProperty("payload", out var pl) && pl.TryGetProperty("client-key", out var ck))
                                        newKey = ck.GetString() ?? newKey;
                                }
                                catch { }
                                PersistTvToken(tv.Id, newKey);
                                try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "ok", CancellationToken.None); } catch { }
                                return new { ok = true, message = $"Paired with {tv.Name} ({tv.Ip})! Auto-Wake & Auto-Power-Off are now ready.", state = GetStateSnapshot() };
                            }
                        }
                    }
                    catch { }
                }
                return new { ok = false, message = $"Could not pair with {tv.Name} ({tv.Ip}). Make sure the LG TV is turned ON, connected to Wi-Fi, and press 'Accept / OK' on the TV prompt." };
            }
            case "samsung_tizen":
            {
                var samRes = await SendSamsungRemoteKeyAsync(tv, null, pairOnly: true, timeoutMs: 22000);
                if (samRes.Ok)
                    return new { ok = true, message = $"Paired with {tv.Name} ({tv.Ip})! Auto-Wake & Power-Off are ready.", state = GetStateSnapshot() };
                return new { ok = false, message = samRes.Message };
            }
            case "roku_ecp":
                PersistTvToken(tv.Id, "roku_ecp_ready");
                return new { ok = true, message = $"{tv.Name} uses Roku ECP — zero pairing required! Power ON/OFF & Volume work immediately.", state = GetStateSnapshot() };
            case "sony_bravia":
                return new { ok = !string.IsNullOrWhiteSpace(tv.SonyPsk), message = !string.IsNullOrWhiteSpace(tv.SonyPsk) ? $"{tv.Name} Pre-Shared Key saved and ready!" : "On your Sony Bravia TV, open Settings → Network → Home Network → IP Control → set Authentication to 'Normal and Pre-Shared Key' (e.g. 0000), then save the key here." };
            default:
                PersistTvToken(tv.Id, "dlna_ready");
                return new { ok = true, message = $"{tv.Name} is ready for 1-click Wi-Fi Movie, Episode & Music Casting via UPnP/DLNA!", state = GetStateSnapshot() };
        }
    }

    private void PersistTvToken(string tvId, string token)
    {
        lock (_lock)
        {
            var dev = _cfg.Devices.FirstOrDefault(d => string.Equals(d.Id, tvId, StringComparison.OrdinalIgnoreCase));
            if (dev != null)
            {
                dev.AuthToken = token;
                dev.Paired = true;
                SaveConfigLocked();
            }
        }
    }

    // =========================================================================
    // 3. MULTI-BRAND POWER ON / POWER OFF / VOLUME / OPEN BROWSER CONTROL
    // =========================================================================
    public async Task<(bool Ok, string Message)> PowerOffActiveSmartTvForDeskSwitchAsync()
    {
        DiscoveredSmartTvDevice? tv;
        bool autoOff, stopCast;
        lock (_lock)
        {
            autoOff = _cfg.AutoPowerOffOnDeskSwitch;
            stopCast = _cfg.StopCastOnDeskSwitch;
            tv = _cfg.Devices.FirstOrDefault(d => string.Equals(d.Id, _cfg.ActiveTvId, StringComparison.OrdinalIgnoreCase))
                 ?? _cfg.Devices.FirstOrDefault();
        }
        if (!autoOff || tv == null) return (false, "");

        if (stopCast && !string.IsNullOrWhiteSpace(tv.AvTransportUrl) && !string.IsNullOrWhiteSpace(_activeCastTitle))
        {
            _ = Task.Run(async () => { try { await SendDlnaAvTransportStopAsync(tv.AvTransportUrl); } catch { } });
            _activeCastTitle = "";
        }

        // Non-LG brands (Samsung, Roku, Sony) or LG paired directly in UniversalSmartTvAndCastService
        if (tv.Brand == "lg_webos")
        {
            if (!string.IsNullOrWhiteSpace(tv.AuthToken))
            {
                var ws = await NativeDisplaySwitchHelper.TrySendDirectWebOsSsapAsync(tv.Ip, tv.AuthToken, "ssap://system/turnOff", timeoutMs: 2200);
                if (ws.SentWebSocket) return (true, $"Powered off {tv.Name} ({tv.Ip})");
            }
            return (false, "");
        }

        var res = await ControlSmartTvAsync("powerOff", null, tv.Id);
        return (res.Ok, res.Message);
    }

    public async Task WakeActiveSmartTvForTvSwitchAsync()
    {
        DiscoveredSmartTvDevice? tv;
        bool autoWake;
        lock (_lock)
        {
            autoWake = _cfg.AutoWakeOnTvSwitch;
            tv = _cfg.Devices.FirstOrDefault(d => string.Equals(d.Id, _cfg.ActiveTvId, StringComparison.OrdinalIgnoreCase))
                 ?? _cfg.Devices.FirstOrDefault();
        }
        if (!autoWake || tv == null || tv.Brand == "lg_webos") return;
        try { await ControlSmartTvAsync("wake", null, tv.Id); } catch { }
    }

    public async Task<(bool Ok, string Message)> ControlSmartTvAsync(string command, string? arg = null, string? tvId = null)
    {
        var tv = ResolveTargetTv(tvId);
        if (tv == null)
            return (false, "No Smart TV selected — scan Wi-Fi or add your TV first.");

        string cmd = (command ?? "").Trim().ToLowerInvariant();
        if (cmd is "wake" or "poweron")
        {
            SendUniversalWakeOnLan(tv.Ip, tv.Mac);
            if (tv.Brand == "roku_ecp")
            {
                try { await LanHttp.PostAsync($"http://{tv.Ip}:8060/keypress/PowerOn", new StringContent("")); } catch { }
            }
            else if (tv.Brand == "sony_bravia" && !string.IsNullOrWhiteSpace(tv.SonyPsk))
            {
                await SendSonyJsonRpcAsync(tv, "/sony/system", "setPowerStatus", "[{\"status\":true}]");
            }
            else if (tv.Brand == "lg_webos" && !string.IsNullOrWhiteSpace(tv.AuthToken))
            {
                _ = Task.Run(() => NativeDisplaySwitchHelper.TrySendDirectWebOsSsapAsync(tv.Ip, tv.AuthToken, "ssap://com.webos.service.tvpower/power/turnOnScreen", timeoutMs: 1800));
            }
            return (true, $"Sent Wake-on-Wi-Fi / Power-ON to {tv.Name} ({tv.Ip}).");
        }

        switch (tv.Brand)
        {
            case "lg_webos":
            {
                string key = !string.IsNullOrWhiteSpace(tv.AuthToken) ? tv.AuthToken : NativeDisplaySwitchHelper.ReadLgTvConfig().SessionKey;
                if (string.IsNullOrWhiteSpace(key))
                    return (false, $"Pair {tv.Name} once first (click 'Pair TV' and press Accept on the LG TV).");
                string uri = cmd switch
                {
                    "poweroff" => "ssap://system/turnOff",
                    "volumeup" => "ssap://audio/volumeUp",
                    "volumedown" => "ssap://audio/volumeDown",
                    "mute" => "ssap://audio/setMute",
                    "openurl" => "ssap://system.launcher/open",
                    _ => ""
                };
                if (string.IsNullOrEmpty(uri)) return (false, $"Unsupported LG command '{command}'.");
                object? payload = cmd == "mute" ? new { mute = true } : (cmd == "openurl" ? new { target = arg ?? "" } : null);
                var r = await NativeDisplaySwitchHelper.TrySendDirectWebOsSsapAsync(tv.Ip, key, uri, payload, timeoutMs: 2600);
                return (r.SentWebSocket, r.SentWebSocket ? $"Sent {command} to {tv.Name} ({tv.Ip})." : r.Detail);
            }
            case "samsung_tizen":
            {
                if (cmd == "openurl" && !string.IsNullOrWhiteSpace(arg))
                {
                    try
                    {
                        await LanHttp.PostAsync($"http://{tv.Ip}:8001/api/v2/applications/org.tizen.browser", new StringContent(""));
                        return (true, $"Opened Samsung Internet on {tv.Name} — navigate to {arg} (or scan QR).");
                    }
                    catch { }
                }
                string samKey = cmd switch
                {
                    "poweroff" => "KEY_POWER",
                    "volumeup" => "KEY_VOLUP",
                    "volumedown" => "KEY_VOLDOWN",
                    "mute" => "KEY_MUTE",
                    "play" => "KEY_PLAY",
                    "pause" => "KEY_PAUSE",
                    _ => ""
                };
                if (string.IsNullOrEmpty(samKey)) return (false, $"Unsupported Samsung command '{command}'.");
                return await SendSamsungRemoteKeyAsync(tv, samKey, pairOnly: false, timeoutMs: 4000);
            }
            case "roku_ecp":
            {
                if (cmd == "poweroff")
                {
                    try
                    {
                        string info = await LanHttp.GetStringAsync($"http://{tv.Ip}:8060/query/device-info");
                        if (info.Contains("<power-mode>DisplayOff</power-mode>", StringComparison.OrdinalIgnoreCase)
                            || info.Contains("<power-mode>Headless</power-mode>", StringComparison.OrdinalIgnoreCase))
                            return (true, $"{tv.Name} is already in standby.");
                    }
                    catch { }
                    var resp = await LanHttp.PostAsync($"http://{tv.Ip}:8060/keypress/PowerOff", new StringContent(""));
                    return (resp.IsSuccessStatusCode, $"Powered off {tv.Name} ({tv.Ip}) via Roku ECP.");
                }
                string rokuKey = cmd switch
                {
                    "volumeup" => "VolumeUp",
                    "volumedown" => "VolumeDown",
                    "mute" => "VolumeMute",
                    "play" or "pause" => "Play",
                    _ => ""
                };
                if (string.IsNullOrEmpty(rokuKey)) return (false, $"Command '{command}' not supported on Roku ECP.");
                var r = await LanHttp.PostAsync($"http://{tv.Ip}:8060/keypress/{rokuKey}", new StringContent(""));
                return (r.IsSuccessStatusCode, $"Sent {rokuKey} to {tv.Name} ({tv.Ip}).");
            }
            case "sony_bravia":
            {
                if (cmd == "poweroff")
                    return await SendSonyJsonRpcAsync(tv, "/sony/system", "setPowerStatus", "[{\"status\":false}]");
                if (cmd == "volumeup")
                    return await SendSonyJsonRpcAsync(tv, "/sony/audio", "setAudioVolume", "[{\"target\":\"speaker\",\"volume\":\"+2\"}]");
                if (cmd == "volumedown")
                    return await SendSonyJsonRpcAsync(tv, "/sony/audio", "setAudioVolume", "[{\"target\":\"speaker\",\"volume\":\"-2\"}]");
                if (cmd == "mute")
                    return await SendSonyJsonRpcAsync(tv, "/sony/audio", "setAudioMute", "[{\"status\":true}]");
                break;
            }
        }

        // Universal UPnP RenderingControl fallback for DLNA Smart TVs
        if (!string.IsNullOrWhiteSpace(tv.RenderingControlUrl) && cmd == "mute")
        {
            bool ok = await SendDlnaRenderingMuteAsync(tv.RenderingControlUrl, true);
            return (ok, ok ? $"Muted {tv.Name} via UPnP RenderingControl." : $"Could not mute {tv.Name}.");
        }
        if (!string.IsNullOrWhiteSpace(tv.AvTransportUrl) && cmd is "pause" or "play" or "stop")
        {
            bool ok = cmd == "stop"
                ? await SendDlnaAvTransportStopAsync(tv.AvTransportUrl)
                : await SendDlnaSimpleTransportActionAsync(tv.AvTransportUrl, cmd == "pause" ? "Pause" : "Play");
            if (cmd == "stop") _activeCastTitle = "";
            return (ok, ok ? $"Sent {cmd.ToUpperInvariant()} to {tv.Name}." : $"DLNA {cmd} failed on {tv.Name}.");
        }

        return (false, $"{FormatBrandLabel(tv.Brand)} does not support '{command}' over LAN without pairing/DLNA.");
    }

    // =========================================================================
    // 4. ZERO-HDMI WIRELESS CINEMA SERVER & 1-CLICK DLNA / WEB CASTING
    // =========================================================================
    public async Task<object> ConfigureWirelessServerAsync(bool enabled, int? port = null, bool startWithApp = false)
    {
        if (enabled && PcProfileManager.LocalOnly) return new { ok=false, message="Casting requires the desktop app.", state=GetStateSnapshot() };
        lock (_lock)
        {
            _cfg.WirelessStartupChosen = true;
            _cfg.WirelessServerEnabled = enabled && startWithApp;
            if (port.HasValue && port.Value is >= 1024 and <= 65500)
                _cfg.WirelessServerPort = port.Value;
            SaveConfigLocked();
        }

        if (!enabled)
        {
            await _lanGate.ChangeAsync(async () =>
            {
                await StopLanStreamServerAsync().ConfigureAwait(false);
                _lanError="";
                return true;
            });
            return new { ok = _lanApp==null, message = "Stopped Wireless TV Cinema & DLNA Stream Server.", state = GetStateSnapshot() };
        }

        bool started = await _lanGate.ChangeAsync(StartLanStreamServerAsync);
        string lanIp = PcProfileManager.DetectLanIp();
        return new
        {
            ok = started,
            message = started
                ? $"Wireless No-HDMI TV Server active at http://{lanIp}:{_boundPort}/tv (ready for 1-click DLNA Cast & Smart TV Browser Cinema)!"
                : $"Could not start Wireless TV Server: {_lanError}",
            state = GetStateSnapshot()
        };
    }

    public async Task<object> CastMediaToTvAsync(string filePath, string? title = null, string? mediaKind = null, string? tvId = null)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return new { ok = false, message = $"Media file not found on disk: {filePath}" };

        object? issued = null;
        bool started = await _lanGate.ChangeAsync(async () =>
        {
            if (_lanApp == null && !await StartLanStreamServerAsync()) return false;
            issued = await IssueCastAsync(filePath, title, mediaKind, tvId);
            return true;
        });
        if (!started || issued == null)
            return new { ok=false, message=$"The LAN media server is unavailable. {_lanError}" };
        return issued;
    }

    private async Task<object> IssueCastAsync(string filePath, string? title, string? mediaKind, string? tvId)
    {
        string cleanTitle = string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(filePath) : title.Trim();
        string kind = string.IsNullOrWhiteSpace(mediaKind) ? InferMediaKind(filePath) : mediaKind.Trim().ToLowerInvariant();
        string token = MintMediaToken(filePath, cleanTitle, kind);
        string lanIp = PcProfileManager.DetectLanIp();
        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        string safeFile = Uri.EscapeDataString("media" + (string.IsNullOrEmpty(ext) ? ".mp4" : ext));
        string directMediaUrl = $"http://{lanIp}:{_boundPort}/media/{token}/{safeFile}";
        string? srtSidecar = FindBestSrtSidecar(filePath);
        string? subSrtUrl = srtSidecar != null ? $"http://{lanIp}:{_boundPort}/subs/{token}/sub.srt" : null;
        string browserAutoplayUrl = $"http://{lanIp}:{_boundPort}/tv?autoplay={token}";

        var tv = ResolveTargetTv(tvId);
        if (tv == null)
        {
            // Auto-run a quick Wi-Fi scan if no TV was discovered yet!
            await DiscoverSmartTvsAsync();
            tv = ResolveTargetTv(tvId);
        }

        if (tv != null && !string.IsNullOrWhiteSpace(tv.AvTransportUrl))
        {
            string mime = GuessMimeType(ext, kind);
            var push = await SendDlnaSetUriAndPlayAsync(tv.AvTransportUrl, directMediaUrl, cleanTitle, mime, kind, subSrtUrl);
            if (push.Ok)
            {
                _activeCastTitle = cleanTitle;
                _activeCastTvName = tv.Name;
                LiveEventBus.Emit(
                    category: "scene_autotune",
                    title: $"Wireless Cast -> {tv.Name}",
                    summary: $"Streaming '{cleanTitle}' over Wi-Fi (Zero HDMI / DLNA Direct-Play)",
                    severity: "success",
                    details: new[] { $"TV: {tv.Name} ({tv.Ip})", $"Stream: {directMediaUrl}" },
                    source: "Wireless TV Cast");
                return new
                {
                    ok = true,
                    method = "dlna_avtransport",
                    streamUrl = directMediaUrl,
                    portalUrl = browserAutoplayUrl,
                    message = $"Streaming '{cleanTitle}' wirelessly to {tv.Name} over Wi-Fi (Zero HDMI)!",
                    state = GetStateSnapshot()
                };
            }
        }

        // Fallback for LG webOS / Samsung Tizen without DLNA MediaRenderer active: auto-launch Smart TV Web Browser straight to the HTML5 player!
        if (tv != null && tv.Brand == "lg_webos")
        {
            var openRes = await ControlSmartTvAsync("openUrl", browserAutoplayUrl, tv.Id);
            if (openRes.Ok)
            {
                _activeCastTitle = cleanTitle;
                _activeCastTvName = tv.Name;
                return new
                {
                    ok = true,
                    method = "lg_browser_autoplay",
                    portalUrl = browserAutoplayUrl,
                    message = $"Opened '{cleanTitle}' directly in {tv.Name}'s WebOS Browser over Wi-Fi (Zero HDMI)!",
                    state = GetStateSnapshot()
                };
            }
        }

        return new
        {
            ok = true,
            method = "browser_portal_ready",
            streamUrl = directMediaUrl,
            portalUrl = browserAutoplayUrl,
            message = tv == null
                ? $"Ready to stream '{cleanTitle}' without HDMI! Open {browserAutoplayUrl} in your Smart TV's Web Browser (or turn your TV ON and click 'Scan Wi-Fi for Smart TVs' for 1-click push)."
                : $"Prepared wireless stream for '{cleanTitle}'! Open {browserAutoplayUrl} on {tv.Name} (DLNA push was not advertised by this TV).",
            state = GetStateSnapshot()
        };
    }

    public object OpenWindowsMiracastWirelessDisplay()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings-connectabledevices:devicediscovery") { UseShellExecute = true });
            return new
            {
                ok = true,
                message = "Opened Windows Wireless Display (Miracast / Win+K)! Click your Smart TV to connect it as a wireless 2nd monitor — zero HDMI cable needed, and Ctrl+Alt+T works wirelessly once connected."
            };
        }
        catch
        {
            try
            {
                Process.Start(new ProcessStartInfo("ms-settings:display") { UseShellExecute = true });
                return new { ok = true, message = "Opened Windows Display Settings — click 'Connect to a wireless display' (Win+K)." };
            }
            catch (Exception ex)
            {
                return new { ok = false, message = ex.Message };
            }
        }
    }

    private async Task<bool> StartLanStreamServerAsync()
    {
        if (PcProfileManager.LocalOnly) { _lanError="LAN hosting disabled for this session."; return false; }
        await StopLanStreamServerAsync().ConfigureAwait(false);
        _lanError = "";
        int desiredPort;
        lock (_lock) desiredPort = _cfg.WirelessServerPort;

        int portToBind = desiredPort; // Bind exactly the port the user approved. Never probe or switch silently.
        try
        {
            var b = WebApplication.CreateBuilder();
            b.Logging.ClearProviders();
            b.WebHost.UseUrls($"http://0.0.0.0:{portToBind}");
            var app = b.Build();

            bool CheckPin(HttpContext ctx)
            {
                bool reqPin;
                string expected;
                lock (_lock)
                {
                    reqPin = _cfg.RequirePinForBrowserPortal;
                    expected = _cfg.BrowserPortalPin;
                }
                if (!reqPin || string.IsNullOrWhiteSpace(expected)) return true;
                string supplied = ctx.Request.Query["pin"].FirstOrDefault() ?? ctx.Request.Headers["X-TV-Pin"].FirstOrDefault() ?? "";
                return string.Equals(supplied.Trim(), expected.Trim(), StringComparison.Ordinal);
            }

            app.MapGet("/tv", (HttpContext ctx) =>
            {
                string html = BuildSmartTvCinemaPortalHtml();
                return Results.Content(html, "text/html; charset=utf-8");
            });

            app.MapGet("/api/tv-catalog", (HttpContext ctx) =>
            {
                if (!CheckPin(ctx))
                    return Results.Json(new { ok = false, pinRequired = true, message = "Enter TV Portal PIN." }, statusCode: 401);

                bool autoTranscode;
                lock (_lock) autoTranscode = _cfg.AutoTranscodeInBrowser;

                var films = _cinema.GetFilms(false, false, false)
                    .Take(160)
                    .Select(f =>
                    {
                        string tok = MintMediaToken(f.FilePath, f.Title, "video");
                        string ext = Path.GetExtension(f.FilePath).ToLowerInvariant();
                        bool browserNative = ext is ".mp4" or ".webm" or ".m4v";
                        bool hasSub = FindBestSrtSidecar(f.FilePath) != null;
                        return new
                        {
                            token = tok,
                            title = f.Title,
                            subtitle = $"{f.Year} • {(f.Is4K ? "4K" : "HD")}{(f.IsHdrOrDoVi ? " HDR" : "")} • {f.SizeGb:0.0} GB",
                            kind = "video",
                            ext,
                            directUrl = $"/media/{tok}/movie{ext}",
                            compatUrl = $"/transcode/{tok}/stream.mp4",
                            preferCompat = autoTranscode && !browserNative,
                            subVttUrl = hasSub ? $"/subs/{tok}/sub.vtt" : ""
                        };
                    })
                    .ToList();

                var episodes = _tvSeries.GetAllLocalEpisodesForCast(160)
                    .Select(ep =>
                    {
                        string tok = MintMediaToken(ep.FilePath, $"{ep.SeriesTitle} {ep.EpisodeCode}", "video");
                        string ext = Path.GetExtension(ep.FilePath).ToLowerInvariant();
                        bool browserNative = ext is ".mp4" or ".webm" or ".m4v";
                        bool hasSub = FindBestSrtSidecar(ep.FilePath) != null;
                        return new
                        {
                            token = tok,
                            title = $"{ep.SeriesTitle} — {ep.EpisodeCode}",
                            subtitle = $"{ep.SizeGb:0.00} GB",
                            kind = "video",
                            ext,
                            directUrl = $"/media/{tok}/episode{ext}",
                            compatUrl = $"/transcode/{tok}/stream.mp4",
                            preferCompat = autoTranscode && !browserNative,
                            subVttUrl = hasSub ? $"/subs/{tok}/sub.vtt" : ""
                        };
                    })
                    .ToList();

                var songs = ScanLocalMusicTracks(160)
                    .Select(tr =>
                    {
                        string tok = MintMediaToken(tr.FilePath, tr.Title, "audio");
                        string ext = Path.GetExtension(tr.FilePath).ToLowerInvariant();
                        return new
                        {
                            token = tok,
                            title = tr.Title,
                            subtitle = ext.TrimStart('.').ToUpperInvariant(),
                            kind = "audio",
                            ext,
                            directUrl = $"/media/{tok}/track{ext}",
                            compatUrl = $"/media/{tok}/track{ext}",
                            preferCompat = false,
                            subVttUrl = ""
                        };
                    })
                    .ToList();

                return Results.Json(new { ok = true, films, episodes, songs });
            });

            // Direct 206 Partial Content Byte-Range Media Stream (for DLNA Direct-Play & native MP4/FLAC/MP3)
            app.MapMethods("/media/{token}/{filename}", new[] { "GET", "HEAD" }, (string token, HttpContext ctx) =>
            {
                if (!TryResolveMediaToken(token, out var entry) || !File.Exists(entry.FilePath))
                    return Results.NotFound();
                ctx.Response.Headers["transferMode.dlna.org"] = "Streaming";
                ctx.Response.Headers["contentFeatures.dlna.org"] = "DLNA.ORG_OP=01;DLNA.ORG_CI=0;DLNA.ORG_FLAGS=01700000000000000000000000000000";
                ctx.Response.Headers["Access-Control-Allow-Origin"] = "*";
                string mime = GuessMimeType(Path.GetExtension(entry.FilePath), entry.Kind);
                return Results.File(entry.FilePath, mime, enableRangeProcessing: true);
            });

            // Zero-GPU Live FFmpeg Fragmented MP4 Remux/AAC Stream (plays any .mkv + DTS/TrueHD/EAC3 inside ANY Smart TV Web Browser!)
            app.MapGet("/transcode/{token}/stream.mp4", async (string token, HttpContext ctx) =>
            {
                if (!TryResolveMediaToken(token, out var entry) || !File.Exists(entry.FilePath))
                {
                    ctx.Response.StatusCode = 404;
                    return;
                }
                string? ffmpeg = ResolveFfmpegPath();
                if (string.IsNullOrWhiteSpace(ffmpeg))
                {
                    ctx.Response.Redirect($"/media/{token}/raw{Path.GetExtension(entry.FilePath)}");
                    return;
                }

                int startSec = int.TryParse(ctx.Request.Query["t"].FirstOrDefault(), out int sv) && sv > 0 ? sv : 0;
                ctx.Response.StatusCode = 200;
                ctx.Response.ContentType = "video/mp4";
                ctx.Response.Headers["Cache-Control"] = "no-store";
                ctx.Response.Headers["Access-Control-Allow-Origin"] = "*";

                var psi = new ProcessStartInfo
                {
                    FileName = ffmpeg,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("-hide_banner");
                psi.ArgumentList.Add("-loglevel");
                psi.ArgumentList.Add("error");
                if (startSec > 0)
                {
                    psi.ArgumentList.Add("-ss");
                    psi.ArgumentList.Add(startSec.ToString());
                }
                psi.ArgumentList.Add("-i");
                psi.ArgumentList.Add(entry.FilePath);
                psi.ArgumentList.Add("-map");
                psi.ArgumentList.Add("0:v:0");
                psi.ArgumentList.Add("-map");
                psi.ArgumentList.Add("0:a:0?");
                psi.ArgumentList.Add("-c:v");
                psi.ArgumentList.Add("copy");
                psi.ArgumentList.Add("-c:a");
                psi.ArgumentList.Add("aac");
                psi.ArgumentList.Add("-b:a");
                psi.ArgumentList.Add("256k");
                psi.ArgumentList.Add("-ac");
                psi.ArgumentList.Add("2");
                psi.ArgumentList.Add("-movflags");
                psi.ArgumentList.Add("frag_keyframe+empty_moov+default_base_moof");
                psi.ArgumentList.Add("-f");
                psi.ArgumentList.Add("mp4");
                psi.ArgumentList.Add("pipe:1");

                using var proc = Process.Start(psi);
                if (proc == null) return;
                _ = proc.StandardError.ReadToEndAsync();
                try
                {
                    await proc.StandardOutput.BaseStream.CopyToAsync(ctx.Response.Body, 65536, ctx.RequestAborted);
                }
                catch { }
                finally
                {
                    try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                }
            });

            // Subtitle Sidecar Endpoint (.srt for Samsung/LG DLNA + on-the-fly .vtt for Smart TV HTML5 Browsers!)
            app.MapGet("/subs/{token}/{format}", (string token, string format) =>
            {
                if (!TryResolveMediaToken(token, out var entry) || !File.Exists(entry.FilePath))
                    return Results.NotFound();
                string? srt = FindBestSrtSidecar(entry.FilePath);
                if (srt == null || !File.Exists(srt))
                    return Results.Content("WEBVTT\n\n", "text/vtt; charset=utf-8");

                string rawSrt = File.ReadAllText(srt);
                if (format.EndsWith(".srt", StringComparison.OrdinalIgnoreCase))
                    return Results.Content(rawSrt, "text/srt; charset=utf-8");

                return Results.Content(ConvertSrtToWebVtt(rawSrt), "text/vtt; charset=utf-8");
            });

            try { await app.StartAsync().ConfigureAwait(false); }
            catch { await app.DisposeAsync().ConfigureAwait(false); throw; }
            _lanApp = app;
            _boundPort = portToBind;
            return true;
        }
        catch (Exception ex)
        {
            _lanError = ex.Message;
            return false;
        }
    }

    private async Task StopLanStreamServerAsync()
    {
        var existing = _lanApp;
        if (existing != null)
        {
            try
            {
                using var cts = new CancellationTokenSource(1500);
                await existing.StopAsync(cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) { _lanError=ex.Message; }
            await existing.DisposeAsync().ConfigureAwait(false);
        }
        _lanApp = null;
        _boundPort = 0;
        _mediaTokens.Clear();
        _activeCastTitle="";
        _activeCastTvName="";
    }

    // =========================================================================
    // 5. PROTOCOL HELPERS (DLNA SOAP, SAMSUNG WSS, SONY RPC, WOL, SUBTITLES)
    // =========================================================================
    public static string BuildDlnaDidlLiteXml(string streamUrl, string title, string mimeType, string mediaKind, string? subtitleSrtUrl = null)
    {
        string safeTitle = SecurityElement.Escape(title) ?? "Media";
        string safeUrl = SecurityElement.Escape(streamUrl) ?? "";
        string upnpClass = mediaKind == "audio"
            ? "object.item.audioItem.musicTrack"
            : "object.item.videoItem.movie";
        string subTags = string.IsNullOrWhiteSpace(subtitleSrtUrl)
            ? ""
            : $"<sec:CaptionInfoEx sec:type=\"srt\">{SecurityElement.Escape(subtitleSrtUrl)}</sec:CaptionInfoEx><sec:CaptionInfo sec:type=\"srt\">{SecurityElement.Escape(subtitleSrtUrl)}</sec:CaptionInfo>";
        return $"<DIDL-Lite xmlns=\"urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:upnp=\"urn:schemas-upnp-org:metadata-1-0/upnp/\" xmlns:sec=\"http://www.sec.co.kr/\"><item id=\"0\" parentID=\"-1\" restricted=\"1\"><dc:title>{safeTitle}</dc:title><upnp:class>{upnpClass}</upnp:class>{subTags}<res protocolInfo=\"http-get:*:{mimeType}:DLNA.ORG_OP=01;DLNA.ORG_CI=0;DLNA.ORG_FLAGS=01700000000000000000000000000000\">{safeUrl}</res></item></DIDL-Lite>";
    }

    public static string ConvertSrtToWebVtt(string srtContent)
    {
        if (string.IsNullOrWhiteSpace(srtContent)) return "WEBVTT\n\n";
        string normalized = srtContent.Replace("\r\n", "\n").TrimStart('\uFEFF');
        string vttBody = Regex.Replace(normalized, @"(\d{2}:\d{2}:\d{2}),(\d{3})", "$1.$2");
        return "WEBVTT\n\n" + vttBody + "\n";
    }

    private static async Task<(bool Ok, string Detail)> SendDlnaSetUriAndPlayAsync(
        string controlUrl,
        string streamUrl,
        string title,
        string mimeType,
        string mediaKind,
        string? subtitleSrtUrl)
    {
        try
        {
            await SendDlnaAvTransportStopAsync(controlUrl);
            string didl = BuildDlnaDidlLiteXml(streamUrl, title, mimeType, mediaKind, subtitleSrtUrl);
            string escapedDidl = SecurityElement.Escape(didl) ?? "";
            string escapedUri = SecurityElement.Escape(streamUrl) ?? "";

            string setSoap =
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\">" +
                "<s:Body><u:SetAVTransportURI xmlns:u=\"urn:schemas-upnp-org:service:AVTransport:1\">" +
                "<InstanceID>0</InstanceID>" +
                $"<CurrentURI>{escapedUri}</CurrentURI>" +
                $"<CurrentURIMetaData>{escapedDidl}</CurrentURIMetaData>" +
                "</u:SetAVTransportURI></s:Body></s:Envelope>";

            using var setReq = new HttpRequestMessage(HttpMethod.Post, controlUrl)
            {
                Content = new StringContent(setSoap, Encoding.UTF8, "text/xml")
            };
            setReq.Headers.TryAddWithoutValidation("SOAPAction", "\"urn:schemas-upnp-org:service:AVTransport:1#SetAVTransportURI\"");
            using var setResp = await LanHttp.SendAsync(setReq);
            if (!setResp.IsSuccessStatusCode)
                return (false, $"SetAVTransportURI HTTP {(int)setResp.StatusCode}");

            bool played = await SendDlnaSimpleTransportActionAsync(controlUrl, "Play");
            return (played, played ? "DLNA playback started" : "SetAVTransportURI succeeded, Play returned error");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private static Task<bool> SendDlnaAvTransportStopAsync(string controlUrl) =>
        SendDlnaSimpleTransportActionAsync(controlUrl, "Stop");

    private static async Task<bool> SendDlnaSimpleTransportActionAsync(string controlUrl, string action)
    {
        try
        {
            string extra = action == "Play" ? "<Speed>1</Speed>" : "";
            string soap =
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\">" +
                $"<s:Body><u:{action} xmlns:u=\"urn:schemas-upnp-org:service:AVTransport:1\"><InstanceID>0</InstanceID>{extra}</u:{action}></s:Body></s:Envelope>";
            using var req = new HttpRequestMessage(HttpMethod.Post, controlUrl)
            {
                Content = new StringContent(soap, Encoding.UTF8, "text/xml")
            };
            req.Headers.TryAddWithoutValidation("SOAPAction", $"\"urn:schemas-upnp-org:service:AVTransport:1#{action}\"");
            using var resp = await LanHttp.SendAsync(req);
            return resp.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    private static async Task<bool> SendDlnaRenderingMuteAsync(string controlUrl, bool mute)
    {
        try
        {
            string soap =
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\">" +
                "<s:Body><u:SetMute xmlns:u=\"urn:schemas-upnp-org:service:RenderingControl:1\">" +
                $"<InstanceID>0</InstanceID><Channel>Master</Channel><DesiredMute>{(mute ? 1 : 0)}</DesiredMute>" +
                "</u:SetMute></s:Body></s:Envelope>";
            using var req = new HttpRequestMessage(HttpMethod.Post, controlUrl)
            {
                Content = new StringContent(soap, Encoding.UTF8, "text/xml")
            };
            req.Headers.TryAddWithoutValidation("SOAPAction", "\"urn:schemas-upnp-org:service:RenderingControl:1#SetMute\"");
            using var resp = await LanHttp.SendAsync(req);
            return resp.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    private async Task<(bool Ok, string Message)> SendSamsungRemoteKeyAsync(
        DiscoveredSmartTvDevice tv,
        string? keyName,
        bool pairOnly,
        int timeoutMs)
    {
        string appNameB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("UltimateControlCenter"));
        string tokPart = !string.IsNullOrWhiteSpace(tv.AuthToken) ? $"&token={Uri.EscapeDataString(tv.AuthToken)}" : "";
        var urls = new[]
        {
            $"wss://{tv.Ip}:8002/api/v2/channels/samsung.remote.control?name={appNameB64}{tokPart}",
            $"ws://{tv.Ip}:8001/api/v2/channels/samsung.remote.control?name={appNameB64}"
        };

        string lastErr = "";
        foreach (var url in urls)
        {
            try
            {
                using var cts = new CancellationTokenSource(timeoutMs);
                using var ws = new ClientWebSocket();
                if (url.StartsWith("wss://", StringComparison.OrdinalIgnoreCase))
                    ws.Options.RemoteCertificateValidationCallback = (_, _, _, _) => true;
                await ws.ConnectAsync(new Uri(url), cts.Token);

                byte[] buf = new byte[4096];
                var res = await ws.ReceiveAsync(buf, cts.Token);
                string reply = Encoding.UTF8.GetString(buf, 0, res.Count);
                if (reply.Contains("ms.channel.unauthorized", StringComparison.OrdinalIgnoreCase))
                {
                    lastErr = "Samsung TV declined pairing — press 'Allow' on your Samsung TV remote when prompted.";
                    continue;
                }

                try
                {
                    using var doc = JsonDocument.Parse(reply);
                    if (doc.RootElement.TryGetProperty("data", out var d) && d.TryGetProperty("token", out var tk) && !string.IsNullOrWhiteSpace(tk.GetString()))
                        PersistTvToken(tv.Id, tk.GetString()!);
                }
                catch { }

                if (!pairOnly && !string.IsNullOrWhiteSpace(keyName))
                {
                    string cmdJson = JsonSerializer.Serialize(new
                    {
                        method = "ms.remote.control",
                        @params = new
                        {
                            Cmd = "Click",
                            DataOfCmd = keyName,
                            Option = "false",
                            TypeOfRemote = "SendRemoteKey"
                        }
                    });
                    await ws.SendAsync(Encoding.UTF8.GetBytes(cmdJson), WebSocketMessageType.Text, true, cts.Token);
                    await Task.Delay(180, cts.Token);
                }

                try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "ok", CancellationToken.None); } catch { }
                return (true, pairOnly ? $"Paired with {tv.Name}!" : $"Sent {keyName} to {tv.Name} ({tv.Ip}).");
            }
            catch (Exception ex)
            {
                lastErr = ex.Message;
            }
        }
        return (false, $"Samsung TV ({tv.Ip}) did not respond: {lastErr}");
    }

    private static async Task<(bool Ok, string Message)> SendSonyJsonRpcAsync(DiscoveredSmartTvDevice tv, string endpointPath, string method, string paramsJsonArray)
    {
        try
        {
            string body = $"{{\"method\":\"{method}\",\"id\":1,\"params\":{paramsJsonArray},\"version\":\"1.0\"}}";
            using var req = new HttpRequestMessage(HttpMethod.Post, $"http://{tv.Ip}{endpointPath}")
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            if (!string.IsNullOrWhiteSpace(tv.SonyPsk))
                req.Headers.TryAddWithoutValidation("X-Auth-PSK", tv.SonyPsk);
            using var resp = await LanHttp.SendAsync(req);
            return (resp.IsSuccessStatusCode, resp.IsSuccessStatusCode
                ? $"Sent {method} to {tv.Name} ({tv.Ip})."
                : $"Sony Bravia HTTP {(int)resp.StatusCode} — check Pre-Shared Key (PSK).");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private static void SendUniversalWakeOnLan(string ip, string macHex)
    {
        if (string.IsNullOrWhiteSpace(macHex)) return;
        try
        {
            var parts = Regex.Split(macHex.Trim(), "[:-]");
            if (parts.Length != 6) return;
            byte[] mac = parts.Select(h => Convert.ToByte(h, 16)).ToArray();
            byte[] pkt = new byte[102];
            for (int i = 0; i < 6; i++) pkt[i] = 0xFF;
            for (int r = 1; r <= 16; r++) Buffer.BlockCopy(mac, 0, pkt, r * 6, 6);

            string bcast = PcProfileManager.DetectBroadcastIp();
            foreach (var bind in GetPrivateLanUnicastAddresses().DefaultIfEmpty(IPAddress.Any))
            {
                try
                {
                    using var udp = new UdpClient(new IPEndPoint(bind, 0)) { EnableBroadcast = true };
                    for (int i = 0; i < 3; i++)
                    {
                        foreach (int port in new[] { 9, 7 })
                        {
                            try { udp.Send(pkt, pkt.Length, bcast, port); } catch { }
                            try { udp.Send(pkt, pkt.Length, "255.255.255.255", port); } catch { }
                            if (!string.IsNullOrWhiteSpace(ip)) { try { udp.Send(pkt, pkt.Length, ip, port); } catch { } }
                        }
                    }
                }
                catch { }
            }
        }
        catch { }
    }

    private DiscoveredSmartTvDevice? ResolveTargetTv(string? tvId)
    {
        lock (_lock)
        {
            ImportPairedLgCompanionDeviceLocked();
            if (!string.IsNullOrWhiteSpace(tvId))
                return _cfg.Devices.FirstOrDefault(d => string.Equals(d.Id, tvId, StringComparison.OrdinalIgnoreCase));
            return _cfg.Devices.FirstOrDefault(d => string.Equals(d.Id, _cfg.ActiveTvId, StringComparison.OrdinalIgnoreCase))
                   ?? _cfg.Devices.FirstOrDefault();
        }
    }

    private string MintMediaToken(string filePath, string title, string kind)
    {
        // Reuse existing valid token for same path so TV browsers don't duplicate entries
        foreach (var kv in _mediaTokens)
        {
            if (kv.Value.ExpiresUtc > DateTime.UtcNow.AddHours(1) && string.Equals(kv.Value.FilePath, filePath, StringComparison.OrdinalIgnoreCase))
                return kv.Key;
        }
        if (_mediaTokens.Count > 600)
        {
            foreach (var kv in _mediaTokens.Where(x => x.Value.ExpiresUtc < DateTime.UtcNow).ToList())
                _mediaTokens.TryRemove(kv.Key, out _);
        }
        string tok = Guid.NewGuid().ToString("N")[..16];
        _mediaTokens[tok] = (filePath, title, kind, DateTime.UtcNow.AddHours(12));
        return tok;
    }

    private bool TryResolveMediaToken(string token, out (string FilePath, string Title, string Kind, DateTime ExpiresUtc) entry)
    {
        if (_mediaTokens.TryGetValue(token ?? "", out entry) && entry.ExpiresUtc > DateTime.UtcNow)
            return true;
        entry = default;
        return false;
    }

    private List<(string Title, string FilePath)> ScanLocalMusicTracks(int maxCount)
    {
        var list = new List<(string Title, string FilePath)>();
        try
        {
            string root = _music.LibraryRootDir;
            if (!Directory.Exists(root)) return list;
            var exts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".flac", ".mp3", ".m4a", ".wav", ".ogg", ".opus" };
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                if (!exts.Contains(Path.GetExtension(f))) continue;
                list.Add((Path.GetFileNameWithoutExtension(f), f));
                if (list.Count >= maxCount) break;
            }
        }
        catch { }
        return list;
    }

    private static string? FindBestSrtSidecar(string videoPath)
    {
        try
        {
            string? dir = Path.GetDirectoryName(videoPath);
            string stem = Path.GetFileNameWithoutExtension(videoPath);
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return null;
            string exact = Path.Combine(dir, stem + ".srt");
            if (File.Exists(exact)) return exact;
            return Directory.EnumerateFiles(dir, stem + ".*.srt").FirstOrDefault();
        }
        catch { return null; }
    }

    private static string? ResolveFfmpegPath()
    {
        string p = PcProfileManager.Current.FfmpegExe;
        if (!string.IsNullOrWhiteSpace(p) && File.Exists(p)) return p;
        return PcProfileManager.FindOnLivePath("ffmpeg.exe");
    }

    private static string InferMediaKind(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".flac" or ".mp3" or ".m4a" or ".wav" or ".ogg" or ".opus" ? "audio" : "video";

    private static string GuessMimeType(string ext, string kind) => ext.ToLowerInvariant() switch
    {
        ".mp4" or ".m4v" => "video/mp4",
        ".mkv" => "video/x-matroska",
        ".webm" => "video/webm",
        ".avi" => "video/x-msvideo",
        ".flac" => "audio/flac",
        ".mp3" => "audio/mpeg",
        ".m4a" => "audio/mp4",
        ".wav" => "audio/wav",
        ".ogg" or ".opus" => "audio/ogg",
        _ => kind == "audio" ? "audio/mpeg" : "video/mp4"
    };

    private static List<IPAddress> GetPrivateLanUnicastAddresses()
    {
        var list = new List<IPAddress>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback))
            {
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork &&
                        PcProfileManager.IsPrivateLanIpv4(ua.Address.ToString(), excludeVirtualBoxHostOnly: true))
                        list.Add(ua.Address);
                }
            }
        }
        catch { }
        return list;
    }

    private static async Task<bool> ProbeTcpAnyAsync(string ip, int[] ports, int timeoutMs)
    {
        foreach (int port in ports)
        {
            try
            {
                using var cts = new CancellationTokenSource(timeoutMs);
                using var c = new TcpClient();
                await c.ConnectAsync(ip, port, cts.Token);
                if (c.Connected) return true;
            }
            catch { }
        }
        return false;
    }

    private static string MatchHeader(string rawHttp, string headerName)
    {
        var m = Regex.Match(rawHttp, $@"(?im)^{Regex.Escape(headerName)}\s*:\s*(.+)$");
        return m.Success ? m.Groups[1].Value.Trim() : "";
    }

    private static Dictionary<string, string> ReadArpIpToMacTable()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var p = Process.Start(new ProcessStartInfo("arp", "-a")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (p == null) return map;
            string txt = p.StandardOutput.ReadToEnd();
            p.WaitForExit(1500);
            foreach (var ln in txt.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var m = Regex.Match(ln, @"(\d{1,3}(?:\.\d{1,3}){3})\s+([0-9a-fA-F]{2}(?:-[0-9a-fA-F]{2}){5})");
                if (m.Success && !m.Groups[2].Value.Equals("ff-ff-ff-ff-ff-ff", StringComparison.OrdinalIgnoreCase))
                    map[m.Groups[1].Value] = m.Groups[2].Value.Replace('-', ':').ToUpperInvariant();
            }
        }
        catch { }
        return map;
    }

    private static string BuildLgWebOsPairingRequestPacket(string? existingKey) =>
        JsonSerializer.Serialize(new
        {
            id = "pair_1",
            type = "register",
            payload = new Dictionary<string, object>
            {
                ["forcePairing"] = false,
                ["pairingType"] = "PROMPT",
                ["client-key"] = existingKey ?? "",
                ["manifest"] = new
                {
                    manifestVersion = 1,
                    appVersion = AppVersionInfo.Version,
                    permissions = new[]
                    {
                        "LAUNCH", "LAUNCH_WEBAPP", "APP_TO_APP", "CLOSE",
                        "CONTROL_AUDIO", "CONTROL_DISPLAY", "CONTROL_INPUT_JOYSTICK",
                        "CONTROL_INPUT_MEDIA_PLAYBACK", "CONTROL_INPUT_TV", "CONTROL_POWER",
                        "READ_CURRENT_CHANNEL", "READ_INSTALLED_APPS", "READ_NETWORK_STATE",
                        "READ_RUNNING_APPS", "READ_TV_CHANNEL_LIST", "WRITE_NOTIFICATION_TOAST"
                    }
                }
            }
        });

    private static string BuildSmartTvCinemaPortalHtml() => """
<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width,initial-scale=1" />
<title>Ultimate Control Center — Smart TV Wireless Cinema</title>
<style>
  :root { color-scheme: dark; }
  * { box-sizing: border-box; }
  body { margin: 0; font-family: system-ui, -apple-system, Segoe UI, Roboto, sans-serif; background: #070a12; color: #eef4ff; padding: 20px; }
  header { display: flex; flex-wrap: wrap; justify-content: space-between; align-items: center; gap: 12px; margin-bottom: 16px; padding-bottom: 12px; border-bottom: 1px solid rgba(56,189,248,.25); }
  h1 { margin: 0; font-size: 23px; color: #38bdf8; }
  .tabs, .controls { display: flex; flex-wrap: wrap; gap: 8px; align-items: center; }
  button, input { font-size: 15px; border-radius: 10px; border: 1px solid rgba(255,255,255,.16); background: #131b2e; color: #eef4ff; padding: 10px 16px; }
  button { cursor: pointer; font-weight: 700; }
  button:focus, button.active { outline: 3px solid #38bdf8; background: #0284c7; border-color: #7dd3fc; }
  .grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(250px, 1fr)); gap: 12px; margin-top: 14px; }
  .item { text-align: left; display: flex; flex-direction: column; gap: 5px; padding: 14px; background: rgba(19,27,46,.9); border: 1px solid rgba(56,189,248,.2); border-radius: 12px; }
  .item strong { font-size: 16px; color: #f8fafc; }
  .item span { font-size: 13px; color: #94a3b8; }
  #playerBox { display: none; margin-bottom: 18px; background: #000; border: 1px solid rgba(56,189,248,.35); border-radius: 14px; padding: 12px; }
  video, audio { width: 100%; max-height: 76vh; background: #000; border-radius: 8px; }
</style>
</head>
<body>
  <header>
    <div>
      <h1>Ultimate Control Center — Wireless TV Cinema</h1>
      <div style="font-size:13px;color:#94a3b8;">Zero-HDMI Wi-Fi Streaming • Use TV Remote D-Pad / OK or Touch</div>
    </div>
    <div class="tabs">
      <button id="tabFilms" class="active" onclick="setTab('films')">Movies</button>
      <button id="tabEpisodes" onclick="setTab('episodes')">TV Series</button>
      <button id="tabSongs" onclick="setTab('songs')">Music</button>
      <input id="q" placeholder="Filter titles..." oninput="render()" />
    </div>
  </header>

  <section id="playerBox">
    <div class="controls" style="justify-content:space-between;margin-bottom:8px;">
      <strong id="nowTitle" style="font-size:16px;color:#7dd3fc;">Now Playing</strong>
      <div class="controls">
        <button id="modeBtn" onclick="toggleStreamMode()">Switch Direct / Browser-Compat Audio</button>
        <button onclick="closePlayer()">Close Player</button>
      </div>
    </div>
    <video id="vid" controls playsinline crossorigin="anonymous"></video>
  </section>

  <div id="status" style="font-size:14px;color:#fbbf24;margin-bottom:8px;"></div>
  <main id="grid" class="grid"></main>

<script>
let catalog = { films: [], episodes: [], songs: [] };
let curTab = 'films';
let curItem = null;
let useCompat = false;
const params = new URLSearchParams(location.search);
let pin = params.get('pin') || '';

async function load() {
  const qs = pin ? ('?pin=' + encodeURIComponent(pin)) : '';
  const r = await fetch('/api/tv-catalog' + qs);
  if (r.status === 401) {
    const entered = prompt('Enter 4-digit TV Portal PIN:');
    if (entered) { pin = entered; return load(); }
    document.getElementById('status').textContent = 'PIN required to browse media library.';
    return;
  }
  const d = await r.json();
  catalog = d;
  document.getElementById('tabFilms').textContent = `Movies (${(d.films||[]).length})`;
  document.getElementById('tabEpisodes').textContent = `TV Series (${(d.episodes||[]).length})`;
  document.getElementById('tabSongs').textContent = `Music (${(d.songs||[]).length})`;
  render();
  const auto = params.get('autoplay');
  if (auto) {
    const all = [...(d.films||[]), ...(d.episodes||[]), ...(d.songs||[])];
    const hit = all.find(x => x.token === auto);
    if (hit) playItem(hit);
  }
}

function setTab(t) {
  curTab = t;
  ['Films','Episodes','Songs'].forEach(n => document.getElementById('tab'+n).classList.toggle('active', n.toLowerCase() === t));
  render();
}

function render() {
  const q = (document.getElementById('q').value || '').toLowerCase().trim();
  const list = (catalog[curTab] || []).filter(x => !q || `${x.title} ${x.subtitle}`.toLowerCase().includes(q));
  const g = document.getElementById('grid');
  g.innerHTML = '';
  list.forEach(it => {
    const b = document.createElement('button');
    b.className = 'item';
    b.innerHTML = `<strong></strong><span></span>`;
    b.querySelector('strong').textContent = it.title;
    b.querySelector('span').textContent = `${it.subtitle} • ${(it.ext||'').replace('.','').toUpperCase()}`;
    b.onclick = () => playItem(it);
    g.appendChild(b);
  });
}

function playItem(it, forceMode = null) {
  curItem = it;
  useCompat = forceMode !== null ? forceMode : !!it.preferCompat;
  const box = document.getElementById('playerBox');
  const v = document.getElementById('vid');
  box.style.display = 'block';
  v.innerHTML = '';
  if (it.subVttUrl) {
    const tr = document.createElement('track');
    tr.kind = 'subtitles'; tr.label = 'Subtitles'; tr.srclang = 'en'; tr.src = it.subVttUrl; tr.default = true;
    v.appendChild(tr);
  }
  v.src = useCompat ? it.compatUrl : it.directUrl;
  document.getElementById('nowTitle').textContent = `${it.title} (${useCompat ? 'Browser-Compatible AAC Stream' : 'Direct Full-Bitrate Stream'})`;
  v.play().catch(() => {});
  window.scrollTo({ top: 0, behavior: 'smooth' });
}

function toggleStreamMode() {
  if (!curItem) return;
  playItem(curItem, !useCompat);
}

function closePlayer() {
  const v = document.getElementById('vid');
  v.pause(); v.removeAttribute('src'); v.load();
  document.getElementById('playerBox').style.display = 'none';
}

load();
</script>
</body>
</html>
""";

    public void Dispose()
    {
        try
        {
            _lanGate.ChangeAsync(async () => { await StopLanStreamServerAsync().ConfigureAwait(false); return true; },shutdown:true)
                .GetAwaiter().GetResult();
        }
        catch { }
    }
}
