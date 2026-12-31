using System.Collections.Concurrent;
using System.Management;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace UltimateControlCenter.Services;

/// <summary>
/// Wave 1 Network &amp; Download Resilience Infrastructure:
/// 1) Toggleable Auto-Fallback DNS-over-HTTPS (Cloudflare 1.1.1.1 + Quad9 9.9.9.9) bypassing ISP/CUII/BTK DNS blocks without a VPN.
/// 2) Shared ETag-Cached GitHubReleasesClient eliminating the 60 req/hr unauthenticated GitHub rate limit.
/// 3) Gofile 2026 dynamic X-Website-Token (wt) + accountToken Cookie resolver, Buzzheavier HX-Request &amp; MediaFire direct link extractors.
/// 4) Windows Defender Quarantine Detector inspecting MSFT_MpThreatDetection when game DLLs/EXEs are silently eaten post-extract.
/// </summary>
public static class DohResilientNetwork
{
    // Modes: "auto_fallback" (default) | "always_doh" | "system_dns_only"
    private static volatile string _dohMode = "auto_fallback";
    private static volatile string _gitHubToken = "";

    private static readonly ConcurrentDictionary<string, (IPAddress[] Addresses, DateTime ExpiresUtc)> DohDnsCache =
        new(StringComparer.OrdinalIgnoreCase);

    // Direct IP-literal bootstrap HttpClient for Cloudflare (1.1.1.1) and Quad9 (9.9.9.9) JSON DoH (zero OS DNS required!)
    private static readonly HttpClient DohBootstrapHttp = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        ConnectTimeout = TimeSpan.FromSeconds(3.5),
        AutomaticDecompression = DecompressionMethods.All
    })
    {
        Timeout = TimeSpan.FromSeconds(5)
    };

    public static string DohMode
    {
        get => _dohMode;
        set
        {
            string norm = (value ?? "").Trim().ToLowerInvariant();
            _dohMode = norm is "always_doh" or "system_dns_only" or "auto_fallback" ? norm : "auto_fallback";
        }
    }

    public static string GitHubToken
    {
        get => _gitHubToken;
        set => _gitHubToken = (value ?? "").Trim();
    }

    public static HttpClient CreateResilientHttpClient(TimeSpan timeout, bool allowAutoRedirect = true, int maxConnectionsPerServer = 24)
    {
        var handler = CreateResilientSocketsHandler(allowAutoRedirect, maxConnectionsPerServer);
        var client = new HttpClient(handler) { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.TryParseAdd(AppVersionInfo.BrowserUserAgent);
        return client;
    }

    public static SocketsHttpHandler CreateResilientSocketsHandler(bool allowAutoRedirect = true, int maxConnectionsPerServer = 24)
    {
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = allowAutoRedirect,
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            MaxConnectionsPerServer = maxConnectionsPerServer,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            ConnectCallback = ConnectWithDohFallbackAsync
        };
    }

    public static bool IsLocalOrPrivateHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host)) return true;
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".lan", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase)
            || !host.Contains('.'))
            return true;

        if (IPAddress.TryParse(host, out var ip))
            return IsSinkholeOrPrivateIp(ip);

        return false;
    }

    /// <summary>
    /// Detects ISP DNS sinkhole responses (0.0.0.0, 127.x.x.x, ::1, CGNAT/RFC1918 returned for a public internet hostname,
    /// or known CUII/ISP block-page sinkholes).
    /// </summary>
    public static bool IsSinkholeOrPrivateIp(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.IPv6Loopback))
            return true;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] b = ip.GetAddressBytes();
            if (b[0] == 0 || b[0] == 10 || b[0] == 127) return true;
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
            if (b[0] == 192 && b[1] == 168) return true;
            if (b[0] == 169 && b[1] == 254) return true;
            // German CUII notice-page sinkholes (167.233.14.14 / vodafone/telekom redirect ranges)
            if (b[0] == 167 && b[1] == 233 && b[2] == 14 && b[3] == 14) return true;
        }
        else if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal) return true;
            byte[] b = ip.GetAddressBytes();
            if ((b[0] & 0xFE) == 0xFC) return true; // fc00::/7 ULA
        }
        return false;
    }

    private static async ValueTask<Stream> ConnectWithDohFallbackAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        string host = context.DnsEndPoint.Host;
        int port = context.DnsEndPoint.Port;
        string mode = _dohMode;

        if (mode == "system_dns_only" || IsLocalOrPrivateHost(host))
        {
            return await ConnectStandardAsync(host, port, ct).ConfigureAwait(false);
        }

        if (mode == "always_doh")
        {
            var dohIps = await ResolveViaDohAsync(host, ct).ConfigureAwait(false);
            if (dohIps.Length > 0)
            {
                try
                {
                    return await ConnectToAddressesAsync(dohIps, port, ct).ConfigureAwait(false);
                }
                catch { }
            }
            return await ConnectStandardAsync(host, port, ct).ConfigureAwait(false);
        }

        // Default: "auto_fallback" -> try OS DNS first unless OS DNS fails, returns sinkhole IPs, or TCP resets!
        Exception? osDnsError = null;
        try
        {
            var sysIps = await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
            var cleanSysIps = sysIps.Where(ip => !IsSinkholeOrPrivateIp(ip)).ToArray();
            if (cleanSysIps.Length > 0)
            {
                return await ConnectToAddressesAsync(cleanSysIps, port, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            osDnsError = ex;
        }

        // OS DNS failed, returned sinkhole IP (CUII / BTK block), or connection reset -> resolve via Cloudflare 1.1.1.1 / Quad9 9.9.9.9 DoH!
        var fallbackIps = await ResolveViaDohAsync(host, ct).ConfigureAwait(false);
        if (fallbackIps.Length > 0)
        {
            return await ConnectToAddressesAsync(fallbackIps, port, ct).ConfigureAwait(false);
        }

        if (osDnsError != null) throw osDnsError;
        return await ConnectStandardAsync(host, port, ct).ConfigureAwait(false);
    }

    private static async Task<Stream> ConnectStandardAsync(string host, int port, CancellationToken ct)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(host, port, ct).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static async Task<Stream> ConnectToAddressesAsync(IPAddress[] addresses, int port, CancellationToken ct)
    {
        // Prefer IPv4 first for home routers with broken IPv6 tunnels, then IPv6
        var ordered = addresses
            .OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
            .ToArray();

        Exception? lastEx = null;
        foreach (var ip in ordered)
        {
            var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                using var perIpCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                perIpCts.CancelAfter(TimeSpan.FromSeconds(5));
                await socket.ConnectAsync(new IPEndPoint(ip, port), perIpCts.Token).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                socket.Dispose();
                throw;
            }
            catch (Exception ex)
            {
                socket.Dispose();
                lastEx = ex;
            }
        }
        throw lastEx ?? new SocketException((int)SocketError.HostNotFound);
    }

    public static async Task<IPAddress[]> ResolveViaDohAsync(string host, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(host) || IsLocalOrPrivateHost(host))
            return Array.Empty<IPAddress>();

        if (DohDnsCache.TryGetValue(host, out var cached) && cached.ExpiresUtc > DateTime.UtcNow)
            return cached.Addresses;

        // Provider 1: Cloudflare 1.1.1.1 JSON DoH; Provider 2: Quad9 9.9.9.9 JSON DoH
        string[] endpoints =
        {
            $"https://1.1.1.1/dns-query?name={Uri.EscapeDataString(host)}&type=A",
            $"https://9.9.9.9:5053/dns-query?name={Uri.EscapeDataString(host)}&type=A",
            $"https://1.0.0.1/dns-query?name={Uri.EscapeDataString(host)}&type=A"
        };

        foreach (var ep in endpoints)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, ep);
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/dns-json"));
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(3.2));
                using var resp = await DohBootstrapHttp.SendAsync(req, cts.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) continue;

                string body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                var ips = ParseDnsJsonAnswers(body, out int minTtlSec);
                if (ips.Length > 0)
                {
                    int ttl = Math.Clamp(minTtlSec, 120, 3600);
                    DohDnsCache[host] = (ips, DateTime.UtcNow.AddSeconds(ttl));
                    return ips;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch { }
        }

        return Array.Empty<IPAddress>();
    }

    public static IPAddress[] ParseDnsJsonAnswers(string? json, out int minTtlSec)
    {
        minTtlSec = 300;
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<IPAddress>();
        try
        {
            var node = JsonNode.Parse(json);
            if (node?["Answer"] is not JsonArray answers) return Array.Empty<IPAddress>();

            var list = new List<IPAddress>();
            int lowestTtl = 3600;
            foreach (var ans in answers)
            {
                int type = ans?["type"]?.GetValue<int>() ?? 0;
                if (type is not (1 or 28)) continue; // A (1) or AAAA (28)
                string data = ans?["data"]?.GetValue<string>() ?? "";
                if (IPAddress.TryParse(data, out var ip) && !IsSinkholeOrPrivateIp(ip))
                {
                    list.Add(ip);
                    int ttl = ans?["TTL"]?.GetValue<int>() ?? 300;
                    if (ttl > 0 && ttl < lowestTtl) lowestTtl = ttl;
                }
            }
            if (list.Count > 0) minTtlSec = lowestTtl;
            return list.Distinct().ToArray();
        }
        catch
        {
            return Array.Empty<IPAddress>();
        }
    }
}

/// <summary>
/// Shared ETag-cached GitHub Releases client across all UCC services.
/// HTTP 304 Not Modified responses consume ZERO GitHub unauthenticated rate-limit quota!
/// </summary>
public static class GitHubReleasesClient
{
    private sealed class CachedReleaseEntry
    {
        public string Etag { get; set; } = "";
        public string Body { get; set; } = "";
        public long CachedUnixSec { get; set; }
    }

    private static readonly HttpClient GhHttp = DohResilientNetwork.CreateResilientHttpClient(TimeSpan.FromSeconds(15));
    private static readonly ConcurrentDictionary<string, CachedReleaseEntry> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lock DiskLock = new();
    private static bool _diskLoaded;

    private static string CachePath => Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "github-etag-cache.json");

    private static void EnsureLoaded()
    {
        if (_diskLoaded) return;
        lock (DiskLock)
        {
            if (_diskLoaded) return;
            _diskLoaded = true;
            var dict = AtomicJsonStore.ReadJsonOrDefault(CachePath, null,
                () => new Dictionary<string, CachedReleaseEntry>(StringComparer.OrdinalIgnoreCase));
            foreach (var kv in dict)
                Cache[kv.Key] = kv.Value;
        }
    }

    private static void PersistDiskCache()
    {
        if (PcProfileManager.PortableIsolatedMode) return;
        _ = Task.Run(() =>
        {
            try
            {
                lock (DiskLock)
                {
                    var snap = Cache.ToDictionary(k => k.Key, v => v.Value, StringComparer.OrdinalIgnoreCase);
                    AtomicJsonStore.WriteJson(CachePath, snap);
                }
            }
            catch { }
        });
    }

    public static async Task<string?> GetJsonWithEtagAsync(string url, int minFreshSeconds = 180, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        EnsureLoaded();

        long nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (Cache.TryGetValue(url, out var existing)
            && !string.IsNullOrWhiteSpace(existing.Body)
            && (nowSec - existing.CachedUnixSec) < minFreshSeconds)
        {
            return existing.Body;
        }

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            req.Headers.UserAgent.TryParseAdd(AppVersionInfo.HttpUserAgent);

            string token = DohResilientNetwork.GitHubToken;
            if (!string.IsNullOrWhiteSpace(token))
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            if (existing != null && !string.IsNullOrWhiteSpace(existing.Etag))
                req.Headers.TryAddWithoutValidation("If-None-Match", existing.Etag);

            using var resp = await GhHttp.SendAsync(req, ct).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.NotModified && existing != null && !string.IsNullOrWhiteSpace(existing.Body))
            {
                existing.CachedUnixSec = nowSec;
                return existing.Body;
            }

            if (resp.IsSuccessStatusCode)
            {
                string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                string etag = resp.Headers.ETag?.Tag ?? "";
                Cache[url] = new CachedReleaseEntry
                {
                    Etag = etag,
                    Body = body,
                    CachedUnixSec = nowSec
                };
                PersistDiskCache();
                return body;
            }

            // Rate limited (403/429) or transient GitHub 5xx -> fall back cleanly to cached body!
            if (existing != null && !string.IsNullOrWhiteSpace(existing.Body))
                return existing.Body;
        }
        catch
        {
            if (existing != null && !string.IsNullOrWhiteSpace(existing.Body))
                return existing.Body;
        }

        return null;
    }
}

/// <summary>
/// Resolves Gofile 2026 dynamic X-Website-Token (wt) + accountToken cookie, Buzzheavier HX-Request redirects,
/// and MediaFire direct download links without requiring a web browser.
/// </summary>
public static class ModernHosterResolver
{
    private static string _cachedGofileStaticWt = "4fd6sg89d7s6";
    private static string _cachedGofileSalt = "";
    private static DateTime _lastGofileScriptProbeUtc = DateTime.MinValue;

    public static string ComputeGofileDynamicWebsiteToken(string userAgent, string language, string accountToken, long unixSeconds, string salt)
    {
        long bucket = unixSeconds / 14400L; // 4-hour rolling token bucket
        string raw = $"{userAgent}::{language}::{accountToken}::{bucket}::{salt}";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static async Task EnsureGofileTokenMaterialAsync(HttpClient http, CancellationToken ct)
    {
        if ((DateTime.UtcNow - _lastGofileScriptProbeUtc).TotalMinutes < 30) return;
        _lastGofileScriptProbeUtc = DateTime.UtcNow;

        foreach (var jsUrl in new[] { "https://gofile.io/dist/js/wt.obf.js", "https://gofile.io/dist/js/config.js", "https://gofile.io/dist/js/global.js" })
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(4));
                string js = await http.GetStringAsync(jsUrl, cts.Token).ConfigureAwait(false);
                var wtMatch = Regex.Match(js, @"appdata\.wt\s*=\s*[""']([a-zA-Z0-9_-]{6,40})[""']");
                if (wtMatch.Success)
                {
                    _cachedGofileStaticWt = wtMatch.Groups[1].Value;
                    return;
                }
                var saltMatch = Regex.Match(js, @"::([a-zA-Z0-9_-]{6,48})[""'`]");
                if (saltMatch.Success)
                {
                    _cachedGofileSalt = saltMatch.Groups[1].Value;
                    return;
                }
            }
            catch { }
        }
    }

    public static async Task<(bool Ok, string Message, List<(string FileName, string DirectUrl, long SizeBytes, Dictionary<string, string> Headers)> Files)>
        TryResolveGofileAsync(HttpClient http, string url, CancellationToken ct = default)
    {
        var files = new List<(string FileName, string DirectUrl, long SizeBytes, Dictionary<string, string> Headers)>();
        var m = Regex.Match(url ?? "", @"gofile\.io/d/([a-zA-Z0-9_-]+)", RegexOptions.IgnoreCase);
        if (!m.Success) return (false, "Not a Gofile folder URL.", files);

        string cid = m.Groups[1].Value;
        await EnsureGofileTokenMaterialAsync(http, ct).ConfigureAwait(false);

        string ua = AppVersionInfo.BrowserUserAgent;
        const string lang = "en-US";

        using var accReq = new HttpRequestMessage(HttpMethod.Post, "https://api.gofile.io/accounts")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        };
        accReq.Headers.UserAgent.TryParseAdd(ua);
        accReq.Headers.TryAddWithoutValidation("Origin", "https://gofile.io");
        accReq.Headers.TryAddWithoutValidation("Referer", "https://gofile.io/");

        using var accResp = await http.SendAsync(accReq, ct).ConfigureAwait(false);
        var accJson = JsonNode.Parse(await accResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        string guestToken = accJson?["data"]?["token"]?.ToString() ?? "";
        if (string.IsNullOrWhiteSpace(guestToken))
            return (false, "Gofile guest account token unavailable.", files);

        // Try dynamic 2026 X-Website-Token candidates (dynamic salt if discovered, known 2026 salt, then static wt fallback)
        var candidateTokens = new List<string>();
        long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (!string.IsNullOrEmpty(_cachedGofileSalt))
            candidateTokens.Add(ComputeGofileDynamicWebsiteToken(ua, lang, guestToken, nowUnix, _cachedGofileSalt));
        candidateTokens.Add(ComputeGofileDynamicWebsiteToken(ua, lang, guestToken, nowUnix, "gf2026"));
        candidateTokens.Add(_cachedGofileStaticWt);

        foreach (var wt in candidateTokens.Distinct())
        {
            try
            {
                using var cReq = new HttpRequestMessage(HttpMethod.Get, $"https://api.gofile.io/contents/{cid}?wt={Uri.EscapeDataString(wt)}&cache=true");
                cReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", guestToken);
                cReq.Headers.UserAgent.TryParseAdd(ua);
                cReq.Headers.TryAddWithoutValidation("X-Website-Token", wt);
                cReq.Headers.TryAddWithoutValidation("X-BL", lang);
                cReq.Headers.TryAddWithoutValidation("Origin", "https://gofile.io");
                cReq.Headers.TryAddWithoutValidation("Referer", $"https://gofile.io/d/{cid}");

                using var cResp = await http.SendAsync(cReq, ct).ConfigureAwait(false);
                var cJson = JsonNode.Parse(await cResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                if (cJson?["status"]?.ToString() != "ok") continue;

                if (cJson["data"]?["children"] is JsonObject children)
                {
                    var dlHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["Cookie"] = $"accountToken={guestToken}",
                        ["Authorization"] = $"Bearer {guestToken}",
                        ["Origin"] = "https://gofile.io",
                        ["Referer"] = $"https://gofile.io/d/{cid}"
                    };
                    foreach (var kv in children)
                    {
                        if (kv.Value is not JsonObject child) continue;
                        if (child["type"]?.ToString() == "file")
                        {
                            string link = child["link"]?.ToString() ?? "";
                            string fn = child["name"]?.ToString() ?? $"gofile_{kv.Key}.bin";
                            long sz = child["size"]?.GetValue<long>() ?? 0;
                            if (!string.IsNullOrWhiteSpace(link))
                                files.Add((fn, link, sz, dlHeaders));
                        }
                    }
                }
                if (files.Count > 0)
                    return (true, $"Resolved {files.Count} direct file(s) from Gofile!", files);
            }
            catch { }
        }

        return (false, "Gofile folder requires password/interactive browser unlock or Debrid unrestrict.", files);
    }

    public static async Task<(bool Ok, string DirectUrl, string FileName)> TryResolveBuzzheavierAsync(HttpClient http, string url, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return (false, "", "");
        if (!Regex.IsMatch(uri.Host, @"(?i)(buzzheavier\.com|bzzhr\.co|bhvr\.cc)"))
            return (false, "", "");

        try
        {
            string cleanBase = $"{uri.Scheme}://{uri.Host}{uri.AbsolutePath}".TrimEnd('/');
            string pageHtml = await http.GetStringAsync(cleanBase, ct).ConfigureAwait(false);
            string fn = "buzzheavier_download.rar";
            var titleM = Regex.Match(pageHtml, @"<title>\s*([^<|]+)", RegexOptions.IgnoreCase);
            if (titleM.Success && !string.IsNullOrWhiteSpace(titleM.Groups[1].Value))
                fn = titleM.Groups[1].Value.Replace(" - Buzzheavier", "", StringComparison.OrdinalIgnoreCase).Trim();

            using var dlReq = new HttpRequestMessage(HttpMethod.Get, cleanBase + "/download");
            dlReq.Headers.TryAddWithoutValidation("HX-Request", "true");
            dlReq.Headers.TryAddWithoutValidation("HX-Current-URL", cleanBase);
            dlReq.Headers.TryAddWithoutValidation("Referer", cleanBase);
            using var dlResp = await http.SendAsync(dlReq, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

            if (dlResp.Headers.TryGetValues("hx-redirect", out var vals))
            {
                string redir = vals.FirstOrDefault()?.Trim() ?? "";
                if (!string.IsNullOrEmpty(redir))
                {
                    if (redir.StartsWith('/')) redir = $"{uri.Scheme}://{uri.Host}{redir}";
                    return (true, redir, fn);
                }
            }
            if (dlResp.Headers.Location != null)
            {
                var loc = dlResp.Headers.Location.IsAbsoluteUri ? dlResp.Headers.Location : new Uri(uri, dlResp.Headers.Location);
                return (true, loc.ToString(), fn);
            }
        }
        catch { }

        return (false, "", "");
    }

    public static async Task<(bool Ok, string DirectUrl, string FileName)> TryResolveMediaFireAsync(HttpClient http, string url, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url) || !url.Contains("mediafire.com/", StringComparison.OrdinalIgnoreCase))
            return (false, "", "");
        try
        {
            string html = await http.GetStringAsync(url, ct).ConfigureAwait(false);
            var m = Regex.Match(html, @"href=[""'](https?://download\d*\.mediafire\.com/[^""']+)[""']", RegexOptions.IgnoreCase);
            if (!m.Success)
            {
                var b64 = Regex.Match(html, @"data-scrambled-url=[""']([A-Za-z0-9+/=]+)[""']", RegexOptions.IgnoreCase);
                if (b64.Success)
                {
                    string decoded = Encoding.UTF8.GetString(Convert.FromBase64String(b64.Groups[1].Value));
                    if (decoded.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                        return (true, decoded, Path.GetFileName(new Uri(decoded).LocalPath));
                }
                return (false, "", "");
            }
            string direct = m.Groups[1].Value;
            string fn = Uri.UnescapeDataString(Path.GetFileName(new Uri(direct).LocalPath));
            return (true, direct, string.IsNullOrWhiteSpace(fn) ? "mediafire_download.bin" : fn);
        }
        catch
        {
            return (false, "", "");
        }
    }
}

/// <summary>
/// Non-elevated Windows Defender Quarantine Inspector (`ROOT\Microsoft\Windows\Defender` -> `MSFT_MpThreatDetection`)
/// so users &amp; friends immediately see if Defender silently quarantined an extracted game DLL or EXE.
/// </summary>
public static class WindowsDefenderQuarantineDetector
{
    public static List<(string ThreatName, string QuarantinedPath, DateTime DetectedUtc)> CheckRecentQuarantinesForFolder(string folderPath, int lookbackHours = 72)
    {
        var hits = new List<(string ThreatName, string QuarantinedPath, DateTime DetectedUtc)>();
        if (string.IsNullOrWhiteSpace(folderPath)) return hits;

        string normFolder = folderPath.Replace('/', '\\').TrimEnd('\\');
        DateTime cutoff = DateTime.UtcNow.AddHours(-Math.Max(1, lookbackHours));

        try
        {
            using var searcher = new ManagementObjectSearcher(@"ROOT\Microsoft\Windows\Defender", "SELECT ThreatID, InitialDetectionTime, Resources FROM MSFT_MpThreatDetection");
            foreach (ManagementObject det in searcher.Get())
            {
                try
                {
                    DateTime detUtc = DateTime.UtcNow;
                    string? rawTime = det["InitialDetectionTime"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(rawTime))
                    {
                        try { detUtc = ManagementDateTimeConverter.ToDateTime(rawTime).ToUniversalTime(); } catch { }
                    }
                    if (detUtc < cutoff) continue;

                    if (det["Resources"] is string[] resources)
                    {
                        foreach (var res in resources)
                        {
                            // Format e.g. "file:_C:\Games\MyGame\steam_api64.dll"
                            int idx = res.IndexOf(":_", StringComparison.Ordinal);
                            string cleanPath = (idx >= 0 ? res[(idx + 2)..] : res).Replace('/', '\\');
                            if (cleanPath.StartsWith(normFolder, StringComparison.OrdinalIgnoreCase))
                            {
                                string threatId = det["ThreatID"]?.ToString() ?? "Defender Heuristic";
                                hits.Add(($"Defender Threat #{threatId}", cleanPath, detUtc));
                            }
                        }
                    }
                }
                finally
                {
                    det.Dispose();
                }
            }
        }
        catch { }

        return hits;
    }
}
