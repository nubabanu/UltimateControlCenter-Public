using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace UltimateControlCenter.Services;

/// <summary>
/// Live PCGamingWiki official MediaWiki API client + Paste-Guide optimized-settings parser
/// backed by per-item-optimal-overrides.json (zero brittle HTML scraping!).
/// </summary>
public sealed class OptimizedGuideImportAndPcgwService
{
    private static readonly HttpClient Http = CreateClient();
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    private readonly ProcessRunner _runner;
    private readonly Lock _fileLock = new();
    private readonly ConcurrentDictionary<string, (DateTime AtUtc, object Payload)> _pcgwCache = new(StringComparer.OrdinalIgnoreCase);

    private string OverridesPath => Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "imported-graphics-guides.json");
    private string LegacySharedOverridesPath => Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "per-item-optimal-overrides.json");

    private static readonly (Regex KeyRx, string Target, string IniKey)[] UeKeyMap =
    {
        (new(@"(?i)\b(shadow|shadows|shadow\s*quality|shadow\s*resolution)\b", RegexOptions.Compiled), "scal", "sg.ShadowQuality"),
        (new(@"(?i)\b(effects|visual\s*effects|vfx|particle)\b", RegexOptions.Compiled), "scal", "sg.EffectsQuality"),
        (new(@"(?i)\b(reflection|reflections|ssr)\b", RegexOptions.Compiled), "scal", "sg.ReflectionQuality"),
        (new(@"(?i)\b(ambient\s*occlusion|ssao|ao)\b", RegexOptions.Compiled), "scal", "sg.AmbientOcclusionQuality"),
        (new(@"(?i)\b(global\s*illumination|lumen|\bgi\b)\b", RegexOptions.Compiled), "scal", "sg.GlobalIlluminationQuality"),
        (new(@"(?i)\b(foliage|vegetation|grass)\b", RegexOptions.Compiled), "scal", "sg.FoliageQuality"),
        (new(@"(?i)\b(view\s*distance|draw\s*distance|visibility)\b", RegexOptions.Compiled), "scal", "sg.ViewDistanceQuality"),
        (new(@"(?i)\b(post[- ]?process|post[- ]?processing)\b", RegexOptions.Compiled), "scal", "sg.PostProcessQuality"),
        (new(@"(?i)\b(anti[- ]?aliasing|\baa\b)\b", RegexOptions.Compiled), "scal", "sg.AntiAliasingQuality"),
        (new(@"(?i)\b(atmosphere|atmospherics|volumetric\s*fog|fog\s*quality)\b", RegexOptions.Compiled), "scal", "sg.AtmosphereQuality"),
        (new(@"(?i)\b(shading|shader\s*quality)\b", RegexOptions.Compiled), "scal", "sg.ShadingQuality")
    };

    public OptimizedGuideImportAndPcgwService(ProcessRunner runner)
    {
        _runner = runner;
    }

    private static HttpClient CreateClient()
    {
        var hc = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        hc.DefaultRequestHeaders.UserAgent.ParseAdd($"{AppVersionInfo.UserAgent} (PCGamingWiki API client)");
        return hc;
    }

    private static string NormKey(string name)
        => Regex.Replace((name ?? "").ToLowerInvariant(), @"[^a-z0-9]", "");

    // =========================================================================
    // 1. LIVE PCGAMINGWIKI OFFICIAL MEDIAWIKI API (NO SCRAPING)
    // =========================================================================
    public async Task<object> FetchPcgwInfoAsync(string gameName, bool offlineMock = false)
    {
        if (string.IsNullOrWhiteSpace(gameName))
            return new { ok = false, message = "Game name required." };

        string cleanName = Regex.Replace(gameName, @"\s*\([^)]*\)\s*", " ").Trim();
        if (_pcgwCache.TryGetValue(cleanName, out var hit) && (DateTime.UtcNow - hit.AtUtc).TotalMinutes < 30)
            return hit.Payload;

        if (offlineMock)
        {
            return new
            {
                ok = true,
                title = cleanName,
                url = $"https://www.pcgamingwiki.com/wiki/{Uri.EscapeDataString(cleanName.Replace(' ', '_'))}",
                engine = "Mock Engine",
                apis = "Direct3D 12",
                hdr = "true",
                ultrawide = "true",
                highFps = "true",
                configPaths = new[] { @"%LOCALAPPDATA%\Mock\Saved\Config\Windows\GameUserSettings.ini" },
                sections = new[] { "Video", "Input", "Issues fixed" }
            };
        }

        try
        {
            string searchUrl = $"https://www.pcgamingwiki.com/w/api.php?action=opensearch&search={Uri.EscapeDataString(cleanName)}&limit=1&format=json";
            string sJson = await Http.GetStringAsync(searchUrl);
            using var sDoc = JsonDocument.Parse(sJson);
            if (sDoc.RootElement.GetArrayLength() < 4 || sDoc.RootElement[1].GetArrayLength() == 0)
                return new { ok = false, message = $"No PCGamingWiki page found for '{cleanName}'." };

            string title = sDoc.RootElement[1][0].GetString() ?? cleanName;
            string pageUrl = sDoc.RootElement[3][0].GetString() ?? $"https://www.pcgamingwiki.com/wiki/{Uri.EscapeDataString(title.Replace(' ', '_'))}";

            string parseUrl = $"https://www.pcgamingwiki.com/w/api.php?action=parse&page={Uri.EscapeDataString(title)}&prop=wikitext|sections&format=json";
            string pJson = await Http.GetStringAsync(parseUrl);
            using var pDoc = JsonDocument.Parse(pJson);
            if (!pDoc.RootElement.TryGetProperty("parse", out var parseObj))
                return new { ok = false, message = $"Could not parse PCGamingWiki page '{title}'." };

            string wt = parseObj.GetProperty("wikitext").GetProperty("*").GetString() ?? "";

            string engine = "";
            var engM = Regex.Match(wt, @"\{\{Infobox game/row/engine\|([^|}\r\n]+)(?:\|build=([^|}\r\n]+))?", RegexOptions.IgnoreCase);
            if (engM.Success)
            {
                engine = CleanWikiText(engM.Groups[1].Value);
                string bld = engM.Groups[2].Success ? CleanWikiText(engM.Groups[2].Value) : "";
                if (!string.IsNullOrWhiteSpace(bld)) engine = $"{engine} ({bld})";
            }

            var apiParts = new List<string>();
            string d3d = ExtractWikiField(wt, "direct3d versions");
            string vk = ExtractWikiField(wt, "vulkan versions");
            string gl = ExtractWikiField(wt, "opengl versions");
            if (!string.IsNullOrWhiteSpace(d3d)) apiParts.Add($"Direct3D {d3d}");
            if (!string.IsNullOrWhiteSpace(vk)) apiParts.Add($"Vulkan {vk}");
            if (!string.IsNullOrWhiteSpace(gl)) apiParts.Add($"OpenGL {gl}");
            string apis = string.Join(", ", apiParts);

            string hdr = ExtractWikiField(wt, "hdr");
            string ultrawide = ExtractWikiField(wt, "ultrawidescreen");
            if (string.IsNullOrWhiteSpace(ultrawide)) ultrawide = ExtractWikiField(wt, "widescreen resolution");
            string highFps = ExtractWikiField(wt, "120 fps");
            if (string.IsNullOrWhiteSpace(highFps)) highFps = ExtractWikiField(wt, "high frame rate");
            string fov = ExtractWikiField(wt, "fov");

            var cfgPaths = new List<string>();
            foreach (Match m in Regex.Matches(wt, @"\{\{Game data/config\|(Windows|Steam|Microsoft Store|Epic(?: Games Store)?|GOG(?:\.com)?|Ubisoft|EA|Battle\.net)\|((?:\{\{[^}]+\}\}|[^\r\n|}])+)", RegexOptions.IgnoreCase))
            {
                string store = m.Groups[1].Value.Trim();
                string rawPath = ExpandPcgwPathVars(m.Groups[2].Value.Trim());
                if (rawPath.Contains('|')) rawPath = rawPath.Split('|')[0].Trim();
                if (string.IsNullOrWhiteSpace(rawPath)) continue;
                string entry = $"{store}: {rawPath}";
                if (!cfgPaths.Contains(entry, StringComparer.OrdinalIgnoreCase))
                    cfgPaths.Add(entry);
                if (cfgPaths.Count >= 6) break;
            }

            var sections = new List<string>();
            if (parseObj.TryGetProperty("sections", out var secArr) && secArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var sc in secArr.EnumerateArray())
                {
                    string ln = sc.TryGetProperty("line", out var lEl) ? (lEl.GetString() ?? "") : "";
                    if (ln.Length > 0 && Regex.IsMatch(ln, @"(?i)(stutter|crash|performance|fps|frame|video|blur|hdr|fov|config|issue|fix|save)"))
                        sections.Add(ln);
                    if (sections.Count >= 10) break;
                }
            }

            var payload = new
            {
                ok = true,
                title,
                url = pageUrl,
                engine = string.IsNullOrWhiteSpace(engine) ? "Unknown" : engine,
                apis = string.IsNullOrWhiteSpace(apis) ? "Unknown" : apis,
                hdr = NormalizeSupportBadge(hdr),
                ultrawide = NormalizeSupportBadge(ultrawide),
                highFps = NormalizeSupportBadge(highFps),
                fov = NormalizeSupportBadge(fov),
                configPaths = cfgPaths,
                sections
            };
            _pcgwCache[cleanName] = (DateTime.UtcNow, payload);
            return payload;
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"PCGamingWiki API lookup failed: {ex.Message}" };
        }
    }

    private static string ExpandPcgwPathVars(string s)
    {
        s = Regex.Replace(s, @"\{\{p\|localappdata\}\}", "%LOCALAPPDATA%", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\{\{p\|appdata\}\}", "%APPDATA%", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\{\{p\|userprofile\}\}", "%USERPROFILE%", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\{\{p\|game\}\}", "<game>", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\{\{p\|documents\}\}", "%DOCUMENTS%", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\{\{p\|([^}|]+)[^}]*\}\}", "<$1>", RegexOptions.IgnoreCase);
        return s.Trim();
    }

    private static string ExtractWikiField(string wt, string key)
    {
        var m = Regex.Match(wt, $@"(?im)\|\s*{Regex.Escape(key)}\s*=\s*([^\r\n|}}]+)");
        return m.Success ? CleanWikiText(m.Groups[1].Value) : "";
    }

    private static string CleanWikiText(string s)
    {
        s = Regex.Replace(s, @"\{\{p\|([^}|]+)[^}]*\}\}", "$1", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\{\{[^}]+\}\}", "");
        s = Regex.Replace(s, @"\[\[(?:[^|\]]*\|)?([^\]]+)\]\]", "$1");
        return s.Replace("'''", "").Replace("''", "").Trim();
    }

    private static string NormalizeSupportBadge(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "—";
        string lo = raw.Trim().ToLowerInvariant();
        if (lo is "true" or "yes") return "Supported ✓";
        if (lo is "false" or "no") return "Not native";
        if (lo is "hackable") return "Via fix/mod";
        if (lo is "limited") return "Limited";
        return raw.Length > 36 ? raw[..36] + "…" : raw;
    }

    // =========================================================================
    // 2. PASTE-GUIDE PARSER -> PER-ITEM-OPTIMAL-OVERRIDES.JSON
    // =========================================================================
    public JsonObject? GetCustomOverride(string? gameName)
    {
        if (string.IsNullOrWhiteSpace(gameName)) return null;
        string key = NormKey(gameName);
        if (string.IsNullOrEmpty(key)) return null;
        lock (_fileLock)
        {
            var root = LoadOverridesRoot();
            if (root["Games"] is JsonObject games && games[key] is JsonObject obj)
                return JsonNode.Parse(obj.ToJsonString())?.AsObject();
        }
        return null;
    }

    public object ImportOptimizedGuide(string gameName, string rawText, string? sourceLabel = null)
    {
        if (string.IsNullOrWhiteSpace(gameName) || string.IsNullOrWhiteSpace(rawText))
            return new { ok = false, message = "Paste at least one 'Setting: Value' line first." };

        var parsed = ParseSettingsText(rawText);
        if (parsed.Count == 0)
            return new { ok = false, message = "No 'Setting: Value' pairs recognized. Try lines like 'Shadows: Medium' or a Markdown table." };

        var scal = new JsonObject();
        var eng = new JsonObject();
        var settingsArr = new JsonArray();

        foreach (var (name, val, why) in parsed)
        {
            string ueVal = MapTextValueToUeScalability(val);
            bool mapped = false;
            if (!string.IsNullOrEmpty(ueVal))
            {
                foreach (var (rx, target, iniKey) in UeKeyMap)
                {
                    if (rx.IsMatch(name))
                    {
                        if (target == "scal") { scal[iniKey] = ueVal; mapped = true; }
                        break;
                    }
                }
            }
            if (Regex.IsMatch(name, @"(?i)volumetric\s*fog") && Regex.IsMatch(val, @"(?i)low|med"))
                eng["r.VolumetricFog.GridPixelSize"] = "16";

            settingsArr.Add(new JsonObject
            {
                ["name"] = name,
                ["value"] = val,
                ["impact"] = mapped ? "Mapped INI" : "In-Game",
                ["why"] = string.IsNullOrWhiteSpace(why) ? "Imported from user guide" : why,
                ["isFree"] = Regex.IsMatch(val, @"(?i)\b(ultra|high|16x|off)\b") && Regex.IsMatch(name, @"(?i)texture|aniso|blur|grain|dof"),
                ["isBigWin"] = Regex.IsMatch(name, @"(?i)shadow|volumetric|fog|ray\s*tracing|reflection|gi|global\s*illumination|vegetation|foliage|hair|cloud")
            });
        }

        string key = NormKey(gameName);
        var profile = new JsonObject
        {
            ["id"] = $"custom-{key}",
            ["title"] = gameName.Trim(),
            ["engine"] = "Custom Imported Guide",
            ["source"] = string.IsNullOrWhiteSpace(sourceLabel) ? "Imported Guide (Custom)" : sourceLabel.Trim(),
            ["estimatedGain"] = $"{parsed.Count} parsed setting(s)",
            ["summary"] = $"Custom imported settings saved to per-item-optimal-overrides.json{(scal.Count > 0 ? $" ({scal.Count} UE INI key(s) auto-mapped for 1-click apply!)" : ".")}",
            ["upscalerTip"] = "",
            ["isCustomImported"] = true,
            ["canApplyIni"] = scal.Count > 0 || eng.Count > 0,
            ["iniConfig"] = new JsonObject { ["scalability"] = scal, ["engine"] = eng },
            ["settings"] = settingsArr,
            ["savedAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
        };

        lock (_fileLock)
        {
            var root = LoadOverridesRoot();
            if (root["Games"] is not JsonObject games)
            {
                games = new JsonObject();
                root["Games"] = games;
            }
            games[key] = profile;
            Directory.CreateDirectory(Path.GetDirectoryName(OverridesPath)!);
            File.WriteAllText(OverridesPath, root.ToJsonString(JsonOpts), new UTF8Encoding(false));
        }

        _runner.Log("Curated Import", $"Saved {parsed.Count} imported optimized setting(s) for {gameName}");
        return new
        {
            ok = true,
            count = parsed.Count,
            mappedUeKeys = scal.Count + eng.Count,
            profile,
            message = $"Imported {parsed.Count} setting(s) for '{gameName}'{(scal.Count > 0 ? $" ({scal.Count} UE INI keys auto-mapped!)" : "")}!"
        };
    }

    public object ClearCustomOverride(string gameName)
    {
        string key = NormKey(gameName);
        lock (_fileLock)
        {
            var root = LoadOverridesRoot();
            if (root["Games"] is JsonObject games && games.Remove(key))
            {
                File.WriteAllText(OverridesPath, root.ToJsonString(JsonOpts), new UTF8Encoding(false));
                return new { ok = true, message = $"Removed custom imported guide for '{gameName}'." };
            }
        }
        return new { ok = false, message = $"No custom imported guide found for '{gameName}'." };
    }

    public static List<(string Name, string Value, string Why)> ParseSettingsText(string raw)
    {
        var results = new List<(string, string, string)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawLine in raw.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.Length < 4 || line.StartsWith("#") || line.StartsWith("---")) continue;
            // Skip markdown table divider rows like | --- | --- |
            if (Regex.IsMatch(line, @"^\|?[\s:\-|]+\|?$")) continue;

            string name = "", val = "", why = "";

            if (line.Contains('|'))
            {
                var cols = line.Trim('|').Split('|').Select(c => CleanMd(c)).Where(c => c.Length > 0).ToArray();
                if (cols.Length >= 2 && !Regex.IsMatch(cols[0], @"^(?i)(setting|option|parameter|graphics)$"))
                {
                    name = cols[0];
                    val = cols[1];
                    if (cols.Length >= 3) why = string.Join(" — ", cols.Skip(2));
                }
            }
            else
            {
                // Strip leading bullets / numbers
                line = Regex.Replace(line, @"^(?:[-*•]\s+|\d+[.)]\s+)", "").Trim();
                // Match "Setting: Value (optional why)" or "**Setting**: Value" or "Setting - Value"
                var m = Regex.Match(line, @"^(.{2,48}?)\s*(?::|—|–|->|=>|=|\s-\s)\s*(.+)$");
                if (m.Success)
                {
                    name = CleanMd(m.Groups[1].Value);
                    string rest = CleanMd(m.Groups[2].Value);
                    // Split optional reason in trailing dash or parens when long
                    var rm = Regex.Match(rest, @"^([^—–(]{1,36}?)\s*(?:[—–]\s*|\(([^)]{4,})\))(.*)$");
                    if (rm.Success && !string.IsNullOrWhiteSpace(rm.Groups[1].Value))
                    {
                        val = rm.Groups[1].Value.Trim();
                        why = !string.IsNullOrWhiteSpace(rm.Groups[2].Value) ? rm.Groups[2].Value.Trim() : rm.Groups[3].Value.Trim();
                    }
                    else
                    {
                        val = rest;
                    }
                }
            }

            if (name.Length < 2 || val.Length < 1 || name.Length > 50 || val.Length > 55) continue;
            if (Regex.IsMatch(name, @"^(?i)(http|https|source|note|summary|upscaler|preset|display mode|resolution)$")) continue;
            if (!seen.Add(name)) continue;
            results.Add((name, val, why));
            if (results.Count >= 30) break;
        }

        return results;
    }

    private static string CleanMd(string s)
        => s.Replace("**", "").Replace("__", "").Replace("`", "").Trim().TrimEnd('.', ',');

    private static string MapTextValueToUeScalability(string val)
    {
        string lo = val.ToLowerInvariant();
        if (Regex.IsMatch(lo, @"\b(low|off|minimum|min)\b")) return "0";
        if (Regex.IsMatch(lo, @"\b(medium|med|normal|original)\b")) return "1";
        if (Regex.IsMatch(lo, @"\b(high)\b")) return "2";
        if (Regex.IsMatch(lo, @"\b(ultra|very\s*high|epic|max|maximum|cinematic|experimental)\b")) return "3";
        return "";
    }

    private JsonObject LoadOverridesRoot()
    {
        try
        {
            if (File.Exists(OverridesPath))
                return JsonNode.Parse(File.ReadAllText(OverridesPath))?.AsObject() ?? new JsonObject { ["Games"] = new JsonObject() };

            // Non-destructive one-time migration of any imported guide entries from legacy shared per-item-optimal-overrides.json
            if (File.Exists(LegacySharedOverridesPath))
            {
                var legacy = JsonNode.Parse(File.ReadAllText(LegacySharedOverridesPath))?.AsObject();
                var migratedGames = new JsonObject();
                if (legacy?["Games"] is JsonObject lg)
                {
                    foreach (var kv in lg)
                    {
                        if (kv.Value is JsonObject go && (go["isCustomImported"]?.GetValue<bool>() == true || go["settings"] != null))
                            migratedGames[kv.Key] = JsonNode.Parse(go.ToJsonString());
                    }
                }
                var fresh = new JsonObject { ["Games"] = migratedGames };
                if (migratedGames.Count > 0)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(OverridesPath)!);
                    File.WriteAllText(OverridesPath, fresh.ToJsonString(JsonOpts), new UTF8Encoding(false));
                }
                return fresh;
            }
        }
        catch { }
        return new JsonObject { ["Games"] = new JsonObject() };
    }
}
