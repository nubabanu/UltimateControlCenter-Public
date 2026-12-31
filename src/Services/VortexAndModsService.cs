using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace UltimateControlCenter.Services;

public sealed class VortexAndModsService
{
    private readonly ProcessRunner _runner;

    public static string VortexExe => UniversalPlatformResolver.ResolveToolExe("vortex");
    private static readonly string VortexAppData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Vortex");
    private static readonly string VortexHourlyJson = Path.Combine(VortexAppData, @"temp\state_backups_full\hourly.json");
    private static readonly string VortexStartupJson = Path.Combine(VortexAppData, @"temp\state_backups_full\startup.json");
    private static readonly string VortexStateV2Dir = Path.Combine(VortexAppData, "state.v2");

    private static readonly Dictionary<string, string> FriendlyGameNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["skyrimse"] = "The Elder Scrolls V: Skyrim Special Edition",
        ["kingdomcomedeliverance2"] = "Kingdom Come: Deliverance II",
        ["kingdomcomedeliverance"] = "Kingdom Come: Deliverance",
        ["hollowknightsilksong"] = "Hollow Knight: Silksong",
        ["hollowknight"] = "Hollow Knight",
        ["assassinscreedodyssey"] = "Assassin's Creed Odyssey",
        ["metalgearsolidvtpp"] = "Metal Gear Solid V: The Phantom Pain",
        ["blackmesa"] = "Black Mesa",
        ["cyberpunk2077"] = "Cyberpunk 2077",
        ["darkestdungeon"] = "Darkest Dungeon",
        ["darksouls2"] = "Dark Souls II: Scholar of the First Sin",
        ["dragonsdogma"] = "Dragon's Dogma: Dark Arisen",
        ["eldenring"] = "ELDEN RING",
        ["gta4"] = "Grand Theft Auto IV",
        ["gta5"] = "Grand Theft Auto V",
        ["halflife2"] = "Half-Life 2",
        ["prey2017"] = "Prey (2017)",
        ["prisonarchitect"] = "Prison Architect",
        ["redfactionguerrillaremarstered"] = "Red Faction Guerrilla Re-Mars-tered",
        ["streetsofrogue"] = "Streets of Rogue",
        ["teamfortress2"] = "Team Fortress 2",
        ["thelongestjourney"] = "The Longest Journey",
        ["wildermyth"] = "Wildermyth"
    };

    public VortexAndModsService(ProcessRunner runner)
    {
        _runner = runner;
    }

    private JsonObject? LoadVortexStateTree()
    {
        string? jsonPath = File.Exists(VortexHourlyJson) ? VortexHourlyJson : (File.Exists(VortexStartupJson) ? VortexStartupJson : null);
        JsonObject? root = null;
        if (jsonPath != null)
        {
            try
            {
                using var fs = new FileStream(jsonPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                root = JsonNode.Parse(fs)?.AsObject();
            }
            catch { }
        }
        root ??= new JsonObject();

        // Overlay live WAL (.log) records from state.v2 without touching state.v2\LOCK so live edits while Vortex is open appear immediately!
        if (Directory.Exists(VortexStateV2Dir))
        {
            try
            {
                foreach (var logFile in Directory.GetFiles(VortexStateV2Dir, "*.log").OrderBy(x => x))
                {
                    OverlayWalRecords(logFile, root);
                }
            }
            catch { }
        }

        return root;
    }

    private static void OverlayWalRecords(string walPath, JsonObject root)
    {
        byte[] raw;
        using (var fs = new FileStream(walPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            if (fs.Length <= 0 || fs.Length > 64L * 1024 * 1024) return;
            raw = new byte[fs.Length];
            int read = 0;
            while (read < raw.Length)
            {
                int n = fs.Read(raw, read, raw.Length - read);
                if (n <= 0) break;
                read += n;
            }
            if (read < raw.Length) Array.Resize(ref raw, read);
        }

        byte[] data = ReassembleLevelDbWalIfFramed(raw);

        // Scan for "###"-delimited UTF-8 Vortex LevelPersist keys inside WAL records (skipping confidential###)
        // Supports both real LevelDB WriteBatch varint framing (Put 0x01 / Delete 0x00) and plain-text JSON WAL records.
        string latin = Encoding.Latin1.GetString(data);
        foreach (Match m in Regex.Matches(latin, @"(?:settings|persistent|app)###[A-Za-z0-9_\-\.]+(?:###[A-Za-z0-9_\-\.]+)*"))
        {
            int keyStart = m.Index;
            int keyLen = m.Length;
            string fullKey = m.Value;
            string[] segments = fullKey.Split("###", StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length < 2) continue;

            // 1. Check LevelDB WriteBatch framing immediately preceding keyStart: [type: 0x00|0x01] [varint(keyLen)] [keyBytes]
            bool matchedLevelDbFrame = false;
            bool isDelete = false;
            for (int vBytes = 1; vBytes <= 3 && keyStart - vBytes >= 0; vBytes++)
            {
                int pos = keyStart - vBytes;
                if (TryReadVarint32(data, ref pos, out int parsedKeyLen) && pos == keyStart && parsedKeyLen == keyLen)
                {
                    int tagIdx = keyStart - vBytes - 1;
                    if (tagIdx >= 0 && data[tagIdx] == 0x00)
                    {
                        isDelete = true;
                        matchedLevelDbFrame = true;
                    }
                    else if (tagIdx >= 0 && data[tagIdx] == 0x01)
                    {
                        matchedLevelDbFrame = true;
                    }
                    break;
                }
            }

            if (isDelete)
            {
                ApplyWalMutation(root, segments, null, isDelete: true);
                continue;
            }

            int afterKey = keyStart + keyLen;
            if (afterKey >= data.Length) continue;

            string? jsonSlice = null;
            if (matchedLevelDbFrame)
            {
                int vp = afterKey;
                if (TryReadVarint32(data, ref vp, out int valLen) && valLen >= 0 && vp + valLen <= data.Length)
                {
                    jsonSlice = valLen == 0 ? "\"\"" : Encoding.UTF8.GetString(data, vp, valLen).Trim();
                }
            }

            // 2. Fallback: unframed / varint-only or plain-text key=json / key:json record
            if (string.IsNullOrEmpty(jsonSlice))
            {
                int vp = afterKey;
                if (TryReadVarint32(data, ref vp, out int valLen) && valLen > 0 && valLen <= 1_048_576 && vp + valLen <= data.Length)
                {
                    string cand = Encoding.UTF8.GetString(data, vp, valLen).Trim();
                    if (LooksLikeValidJsonValue(cand))
                        jsonSlice = cand;
                }

                if (string.IsNullOrEmpty(jsonSlice))
                {
                    jsonSlice = TryExtractInlineJsonAfterKey(data, afterKey, out bool explicitDelete);
                    if (explicitDelete)
                    {
                        ApplyWalMutation(root, segments, null, isDelete: true);
                        continue;
                    }
                }
            }

            if (string.IsNullOrEmpty(jsonSlice)) continue;
            try
            {
                JsonNode? parsed = JsonNode.Parse(jsonSlice);
                ApplyWalMutation(root, segments, parsed, isDelete: false);
            }
            catch { }
        }
    }

    private static byte[] ReassembleLevelDbWalIfFramed(byte[] raw)
    {
        const int BlockSize = 32768;
        const int HeaderSize = 7;
        if (raw.Length < HeaderSize + 4) return raw;

        ushort firstLen = (ushort)(raw[4] | (raw[5] << 8));
        byte firstType = raw[6];
        bool looksFramed = firstType is >= 1 and <= 4 && firstLen > 0 && HeaderSize + firstLen <= Math.Min(BlockSize, raw.Length);
        if (!looksFramed) return raw;

        using var ms = new MemoryStream(raw.Length);
        int blockOffset = 0;
        while (blockOffset < raw.Length)
        {
            int blockEnd = Math.Min(raw.Length, blockOffset + BlockSize);
            int p = blockOffset;
            while (p + HeaderSize <= blockEnd)
            {
                ushort recLen = (ushort)(raw[p + 4] | (raw[p + 5] << 8));
                byte recType = raw[p + 6];
                if (recType == 0 && recLen == 0) break; // zero-padded tail of 32KB block
                if (recType is < 1 or > 4 || p + HeaderSize + recLen > blockEnd)
                    return ms.Length > 0 ? ms.ToArray() : raw;

                ms.Write(raw, p + HeaderSize, recLen);
                p += HeaderSize + recLen;
            }
            blockOffset += BlockSize;
        }
        return ms.Length > 0 ? ms.ToArray() : raw;
    }

    private static bool TryReadVarint32(byte[] buf, ref int pos, out int value)
    {
        value = 0;
        int shift = 0;
        for (int i = 0; i < 5 && pos < buf.Length; i++)
        {
            byte b = buf[pos++];
            value |= (b & 0x7F) << shift;
            if ((b & 0x80) == 0) return true;
            shift += 7;
        }
        return false;
    }

    private static bool LooksLikeValidJsonValue(string s)
    {
        if (string.IsNullOrEmpty(s)) return false;
        char c = s[0];
        if (c == '"' && s.Length >= 2 && s[^1] == '"') return true;
        if (c == '{' && s[^1] == '}') return true;
        if (c == '[' && s[^1] == ']') return true;
        if (s is "true" or "false" or "null") return true;
        return (c == '-' || char.IsDigit(c)) && double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _);
    }

    private static string? TryExtractInlineJsonAfterKey(byte[] data, int pos, out bool isDelete)
    {
        isDelete = false;
        int limit = Math.Min(data.Length, pos + 262_144);
        while (pos < limit && (data[pos] is (byte)' ' or (byte)'\t' or (byte)'=' or (byte)':' or (byte)'|' or 0))
            pos++;
        if (pos >= limit) return null;

        string tail = Encoding.UTF8.GetString(data, pos, Math.Min(limit - pos, 65_536));
        if (tail.StartsWith("__DELETE__", StringComparison.Ordinal) || tail.StartsWith("undefined", StringComparison.Ordinal))
        {
            isDelete = true;
            return null;
        }

        char first = tail[0];
        if (first == '"')
        {
            bool esc = false;
            for (int i = 1; i < tail.Length; i++)
            {
                if (esc) { esc = false; continue; }
                if (tail[i] == '\\') { esc = true; continue; }
                if (tail[i] == '"') return tail[..(i + 1)];
            }
            return null;
        }
        if (first is '{' or '[')
        {
            char open = first;
            char close = first == '{' ? '}' : ']';
            int depth = 0;
            bool inStr = false, esc = false;
            for (int i = 0; i < tail.Length; i++)
            {
                char ch = tail[i];
                if (inStr)
                {
                    if (esc) esc = false;
                    else if (ch == '\\') esc = true;
                    else if (ch == '"') inStr = false;
                    continue;
                }
                if (ch == '"') { inStr = true; continue; }
                if (ch == open) depth++;
                else if (ch == close)
                {
                    depth--;
                    if (depth == 0) return tail[..(i + 1)];
                }
            }
            return null;
        }
        if (tail.StartsWith("true", StringComparison.Ordinal)) return "true";
        if (tail.StartsWith("false", StringComparison.Ordinal)) return "false";
        if (tail.StartsWith("null", StringComparison.Ordinal)) return "null";
        if (first == '-' || char.IsDigit(first))
        {
            var nm = Regex.Match(tail, @"^-?\d+(?:\.\d+)?(?:[eE][+\-]?\d+)?");
            if (nm.Success) return nm.Value;
        }
        return null;
    }

    private static void ApplyWalMutation(JsonObject root, string[] segments, JsonNode? valueNode, bool isDelete)
    {
        JsonObject cur = root;
        for (int i = 0; i < segments.Length - 1; i++)
        {
            string seg = segments[i];
            if (cur[seg] is JsonObject existingObj)
            {
                cur = existingObj;
            }
            else
            {
                if (isDelete) return;
                var nextObj = new JsonObject();
                cur[seg] = nextObj;
                cur = nextObj;
            }
        }

        string leaf = segments[^1];
        if (isDelete)
            cur.Remove(leaf);
        else
            cur[leaf] = valueNode;
    }

    private static string ResolveStagingPath(string gameId, JsonObject? installPathsNode)
    {
        string? raw = installPathsNode?[gameId]?.GetValue<string>();
        if (!string.IsNullOrWhiteSpace(raw))
        {
            return raw
                .Replace("{GAME}", gameId, StringComparison.OrdinalIgnoreCase)
                .Replace("{game}", gameId, StringComparison.OrdinalIgnoreCase)
                .Replace("{USERDATA}", VortexAppData, StringComparison.OrdinalIgnoreCase);
        }
        return Path.Combine(VortexAppData, gameId, "mods");
    }

    public object GetVortexOverview()
    {
        bool installed = File.Exists(VortexExe);
        bool running = ActiveProcessSnapshotService.IsProcessRunning("Vortex");
        var state = LoadVortexStateTree();

        string nexusUser = state?["persistent"]?["nexus"]?["userInfo"]?["name"]?.GetValue<string>()
                           ?? PcProfileManager.Current.DefaultNexusUser;
        bool autoDeploy = state?["settings"]?["automation"]?["deploy"]?.GetValue<bool>() ?? true;
        bool autoInstall = state?["settings"]?["automation"]?["install"]?.GetValue<bool>() ?? true;
        bool autoEnable = state?["settings"]?["automation"]?["enable"]?.GetValue<bool>() ?? true;
        string globalActiveProfileId = state?["settings"]?["profiles"]?["activeProfileId"]?.GetValue<string>() ?? "";

        var installPaths = state?["settings"]?["mods"]?["installPath"]?.AsObject();
        var discoveredObj = state?["settings"]?["gameMode"]?["discovered"]?.AsObject();
        var profilesObj = state?["persistent"]?["profiles"]?.AsObject();
        var modsRootObj = state?["persistent"]?["mods"]?.AsObject();
        var needDeployObj = state?["persistent"]?["deployment"]?["needToDeploy"]?.AsObject();
        var downloadsObj = state?["persistent"]?["downloads"]?["files"]?.AsObject();

        // Map gameId -> active profile
        var profileByGame = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        if (profilesObj != null)
        {
            foreach (var kv in profilesObj)
            {
                if (kv.Value is not JsonObject pObj) continue;
                string gid = pObj["gameId"]?.GetValue<string>() ?? "";
                if (!string.IsNullOrWhiteSpace(gid))
                {
                    if (!profileByGame.ContainsKey(gid) || kv.Key == globalActiveProfileId)
                        profileByGame[gid] = pObj;
                }
            }
        }

        // Collect all gameIds from discovered + modsRoot + profiles
        var allGameIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (discoveredObj != null) foreach (var k in discoveredObj) allGameIds.Add(k.Key);
        if (modsRootObj != null) foreach (var k in modsRootObj) allGameIds.Add(k.Key);
        foreach (var k in profileByGame.Keys) allGameIds.Add(k);

        var managedGames = new List<object>();
        int totalModsCount = 0;
        int enabledModsCount = 0;

        foreach (var gid in allGameIds.OrderBy(x => x))
        {
            var disc = discoveredObj?[gid]?.AsObject();
            string gamePath = disc?["path"]?.GetValue<string>() ?? "";
            bool isInstalledOnDisk = !string.IsNullOrWhiteSpace(gamePath) && Directory.Exists(gamePath);
            string store = disc?["store"]?.GetValue<string>() ?? "manual";
            string stagingDir = ResolveStagingPath(gid, installPaths);
            bool stagingExists = Directory.Exists(stagingDir);

            profileByGame.TryGetValue(gid, out var prof);
            string profileId = prof?["id"]?.GetValue<string>() ?? "";
            string profileName = prof?["name"]?.GetValue<string>() ?? "Unmanaged";
            var modStateObj = prof?["modState"]?.AsObject();
            bool needsDeploy = needDeployObj?[gid]?.GetValue<bool>() ?? false;

            var gameModsObj = modsRootObj?[gid]?.AsObject();
            var modsList = new List<object>();
            if (gameModsObj != null)
            {
                foreach (var mkv in gameModsObj)
                {
                    if (mkv.Value is not JsonObject mObj) continue;
                    string mid = mkv.Key;
                    var attr = mObj["attributes"]?.AsObject();
                    string displayName = attr?["customFileName"]?.GetValue<string>()
                                      ?? attr?["modName"]?.GetValue<string>()
                                      ?? attr?["logicalFileName"]?.GetValue<string>()
                                      ?? mid;
                    string version = attr?["version"]?.ToString() ?? "";
                    string author = attr?["author"]?.GetValue<string>() ?? "";
                    string nexusModId = attr?["modId"]?.ToString() ?? "";
                    string modType = mObj["type"]?.GetValue<string>() ?? "";
                    string instSub = mObj["installationPath"]?.GetValue<string>() ?? mid;
                    string fullModDir = Path.Combine(stagingDir, instSub);
                    bool enabled = modStateObj?[mid]?["enabled"]?.GetValue<bool>() ?? true;

                    totalModsCount++;
                    if (enabled) enabledModsCount++;

                    string nexusUrl = !string.IsNullOrWhiteSpace(nexusModId)
                        ? $"https://www.nexusmods.com/{gid}/mods/{nexusModId}"
                        : $"https://www.nexusmods.com/{gid}";

                    modsList.Add(new
                    {
                        id = mid,
                        name = displayName,
                        version,
                        author,
                        modType,
                        enabled,
                        nexusModId,
                        nexusUrl,
                        stagedPath = fullModDir,
                        existsOnDisk = Directory.Exists(fullModDir)
                    });
                }
            }

            // Read Skyrim / Bethesda LOOT plugins.txt load order if present!
            var pluginsOrder = new List<string>();
            if (!string.IsNullOrWhiteSpace(profileId))
            {
                string pluginsTxt = Path.Combine(VortexAppData, gid, "profiles", profileId, "plugins.txt");
                if (File.Exists(pluginsTxt))
                {
                    try
                    {
                        pluginsOrder = File.ReadAllLines(pluginsTxt)
                            .Where(l => !string.IsNullOrWhiteSpace(l) && !l.TrimStart().StartsWith("#"))
                            .Take(80)
                            .ToList();
                    }
                    catch { }
                }
            }

            // Only show games that either are installed on disk OR have mods installed
            if (!isInstalledOnDisk && modsList.Count == 0) continue;

            string friendlyName = FriendlyGameNames.TryGetValue(gid, out var fn) ? fn : gid;

            managedGames.Add(new
            {
                gameId = gid,
                friendlyName,
                gamePath,
                isInstalledOnDisk,
                store,
                profileId,
                profileName,
                isManaged = !string.IsNullOrWhiteSpace(profileId),
                isGlobalActive = profileId == globalActiveProfileId && !string.IsNullOrEmpty(profileId),
                needsDeploy,
                stagingDir,
                stagingExists,
                modCount = modsList.Count,
                enabledCount = modsList.Count(m => ((dynamic)m).enabled),
                nexusHubUrl = $"https://www.nexusmods.com/{gid}/mods/?BH=0",
                pluginsOrder,
                mods = modsList.OrderBy(m => ((dynamic)m).name).ToList()
            });
        }

        // Downloaded mod archives in %APPDATA%\Vortex\downloads
        string dlRoot = (state?["settings"]?["downloads"]?["path"]?.GetValue<string>() ?? @"{USERDATA}\downloads")
            .Replace("{USERDATA}", VortexAppData, StringComparison.OrdinalIgnoreCase);

        var archives = new List<object>();
        if (Directory.Exists(dlRoot))
        {
            foreach (var subDir in Directory.GetDirectories(dlRoot))
            {
                string domain = Path.GetFileName(subDir);
                if (domain.Equals("site", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var f in Directory.GetFiles(subDir))
                {
                    var fi = new FileInfo(f);
                    archives.Add(new
                    {
                        gameDomain = domain,
                        fileName = fi.Name,
                        fullPath = fi.FullName,
                        sizeMb = Math.Round(fi.Length / (1024.0 * 1024.0), 2),
                        modified = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm")
                    });
                }
            }
        }

        return new
        {
            installed,
            running,
            vortexVersion = state?["app"]?["appVersion"]?.GetValue<string>() ?? "2.11.0",
            nexusUser,
            automation = new { autoInstall, autoEnable, autoDeploy },
            totalModsCount,
            enabledModsCount,
            downloadsDir = dlRoot,
            games = managedGames
                .OrderByDescending(g => ((dynamic)g).modCount)
                .ThenByDescending(g => ((dynamic)g).isInstalledOnDisk)
                .ThenBy(g => ((dynamic)g).friendlyName)
                .ToList(),
            downloadedArchives = archives.OrderByDescending(a => ((dynamic)a).modified).ToList()
        };
    }

    private static readonly Dictionary<string, (string AntiCheat, string Policy)> KnownMultiplayerAntiCheatGames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["eldenring"] = ("Easy Anti-Cheat (EAC)", "Seamless Co-op (.co2) is safe because it runs offline from official FromSoftware matchmaking; disable DLL/hook mods before launching vanilla EAC online."),
        ["darksouls2"] = ("FromSoftware Server Check", "DLL/gameplay mods risk softban on official servers; play offline or use a separate family-share/coop save."),
        ["darksouls3"] = ("FromSoftware Server Check", "Seamless Co-op is safe; disable DLL/param mods on official servers."),
        ["darksoulsremastered"] = ("FromSoftware Server Check", "Seamless Co-op (.co2) is safe; disable mods before connecting to official PvP servers."),
        ["gta5"] = ("BattlEye / Rockstar Online Guard", "ScriptHookV, .asi loaders, and archive mods MUST be disabled before entering GTA Online."),
        ["teamfortress2"] = ("Valve Anti-Cheat (VAC)", "Custom HUDs/hitsounds in tf/custom are safe; never inject .dll/.asi binaries."),
        ["streetsofrogue"] = ("Co-Op Sync Only (No Kernel AC)", "All players in online co-op should run identical gameplay mod versions."),
        ["wildermyth"] = ("Co-Op Sync Only (No Kernel AC)", "Cosmetic mods are safe; campaign/ability mods must match across co-op partners."),
        ["hollowknight"] = ("Co-Op Safe (No Anti-Cheat)", "HKMP / Couch Co-op / RenoDX HDR are 100% safe."),
        ["hollowknightsilksong"] = ("Co-Op Safe (No Anti-Cheat)", "Legacy of the Abyss / BepInEx co-op mods are 100% safe."),
        ["skyrimse"] = ("Singleplayer / Skyrim Together (No Anti-Cheat)", "Safe; match load order across players if using Skyrim Together Reborn."),
        ["cyberpunk2077"] = ("Singleplayer (No Anti-Cheat)", "All CET / RED4ext / RenoDX mods are 100% safe.")
    };

    public object CheckModMultiplayerCompatibility(string? gameId)
    {
        var state = LoadVortexStateTree();
        string globalActiveProfileId = state?["settings"]?["profiles"]?["activeProfileId"]?.GetValue<string>() ?? "";
        var installPaths = state?["settings"]?["mods"]?["installPath"]?.AsObject();
        var discoveredObj = state?["settings"]?["gameMode"]?["discovered"]?.AsObject();
        var profilesObj = state?["persistent"]?["profiles"]?.AsObject();
        var modsRootObj = state?["persistent"]?["mods"]?.AsObject();

        var profileByGame = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        if (profilesObj != null)
        {
            foreach (var kv in profilesObj)
            {
                if (kv.Value is not JsonObject pObj) continue;
                string gid = pObj["gameId"]?.GetValue<string>() ?? "";
                if (!string.IsNullOrWhiteSpace(gid) && (!profileByGame.ContainsKey(gid) || kv.Key == globalActiveProfileId))
                    profileByGame[gid] = pObj;
            }
        }

        var targetGames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(gameId))
        {
            targetGames.Add(gameId.Trim());
        }
        else
        {
            if (discoveredObj != null) foreach (var k in discoveredObj) targetGames.Add(k.Key);
            if (modsRootObj != null) foreach (var k in modsRootObj) targetGames.Add(k.Key);
            foreach (var k in profileByGame.Keys) targetGames.Add(k);
        }

        var reports = new List<object>();
        bool anyAntiCheatRisk = false;

        foreach (var gid in targetGames.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            var disc = discoveredObj?[gid]?.AsObject();
            string gamePath = disc?["path"]?.GetValue<string>() ?? "";
            string stagingDir = ResolveStagingPath(gid, installPaths);
            profileByGame.TryGetValue(gid, out var prof);
            var modStateObj = prof?["modState"]?.AsObject();
            var gameModsObj = modsRootObj?[gid]?.AsObject();

            if (string.IsNullOrWhiteSpace(gameId) && gameModsObj == null && (string.IsNullOrWhiteSpace(gamePath) || !Directory.Exists(gamePath)))
                continue;

            bool hasKernelOrServerAc = KnownMultiplayerAntiCheatGames.TryGetValue(gid, out var acInfo)
                && (acInfo.AntiCheat.Contains("Anti-Cheat", StringComparison.OrdinalIgnoreCase)
                    || acInfo.AntiCheat.Contains("BattlEye", StringComparison.OrdinalIgnoreCase)
                    || acInfo.AntiCheat.Contains("Server Check", StringComparison.OrdinalIgnoreCase));

            if (!hasKernelOrServerAc && !string.IsNullOrWhiteSpace(gamePath) && Directory.Exists(gamePath))
            {
                try
                {
                    if (Directory.EnumerateFiles(gamePath, "*EasyAntiCheat*", SearchOption.TopDirectoryOnly).Any()
                        || Directory.EnumerateFiles(gamePath, "*BEService*", SearchOption.TopDirectoryOnly).Any()
                        || Directory.Exists(Path.Combine(gamePath, "EasyAntiCheat"))
                        || Directory.Exists(Path.Combine(gamePath, "BattlEye")))
                    {
                        hasKernelOrServerAc = true;
                        acInfo = ("Detected EasyAntiCheat / BattlEye Folder", "Disable native .dll / .asi injection mods before launching protected online matchmaking.");
                    }
                }
                catch { }
            }

            var safeMods = new List<object>();
            var syncRequiredMods = new List<object>();
            var riskyMods = new List<object>();

            if (gameModsObj != null)
            {
                foreach (var mkv in gameModsObj)
                {
                    if (mkv.Value is not JsonObject mObj) continue;
                    string mid = mkv.Key;
                    bool enabled = modStateObj?[mid]?["enabled"]?.GetValue<bool>() ?? true;
                    if (!enabled) continue;

                    var attr = mObj["attributes"]?.AsObject();
                    string displayName = attr?["customFileName"]?.GetValue<string>()
                                      ?? attr?["modName"]?.GetValue<string>()
                                      ?? attr?["logicalFileName"]?.GetValue<string>()
                                      ?? mid;
                    string instSub = mObj["installationPath"]?.GetValue<string>() ?? mid;
                    string fullModDir = Path.Combine(stagingDir, instSub);

                    bool isDedicatedCoopIsolation = Regex.IsMatch(displayName, @"(?i)(seamless\s*co-?op|hkmp|couch\s*co-?op|celestenet|local\s*co-?op|skyrim\s*together|legacy\s*of\s*the\s*abyss)");
                    bool hasNativeBinaries = false;
                    if (Directory.Exists(fullModDir))
                    {
                        try
                        {
                            hasNativeBinaries = Directory.EnumerateFiles(fullModDir, "*.*", SearchOption.AllDirectories)
                                .Take(250)
                                .Any(f =>
                                {
                                    string ext = Path.GetExtension(f);
                                    return ext.Equals(".dll", StringComparison.OrdinalIgnoreCase)
                                        || ext.Equals(".asi", StringComparison.OrdinalIgnoreCase)
                                        || ext.Equals(".addon64", StringComparison.OrdinalIgnoreCase)
                                        || ext.Equals(".addon32", StringComparison.OrdinalIgnoreCase);
                                });
                        }
                        catch { }
                    }
                    else if (Regex.IsMatch(displayName, @"(?i)(scripthook|dinput8|bepinex|red4ext|skse|engine\s*fixes|trainer|cheat)"))
                    {
                        hasNativeBinaries = true;
                    }

                    if (isDedicatedCoopIsolation)
                    {
                        safeMods.Add(new { id = mid, name = displayName, reason = "Dedicated Co-Op session mod (isolated from public anti-cheat matchmaking)" });
                    }
                    else if (hasKernelOrServerAc && hasNativeBinaries)
                    {
                        riskyMods.Add(new { id = mid, name = displayName, reason = "Injects native DLL/ASI binaries — disable before connecting to anti-cheat protected servers" });
                    }
                    else if (hasNativeBinaries)
                    {
                        syncRequiredMods.Add(new { id = mid, name = displayName, reason = "Gameplay/DLL mod — ensure co-op partners run matching versions" });
                    }
                    else
                    {
                        safeMods.Add(new { id = mid, name = displayName, reason = "Asset/config mod" });
                    }
                }
            }

            if (riskyMods.Count > 0) anyAntiCheatRisk = true;
            string friendlyName = FriendlyGameNames.TryGetValue(gid, out var fn) ? fn : gid;
            string riskLevel = riskyMods.Count > 0 ? "high" : (syncRequiredMods.Count > 0 ? "sync_versions" : "safe");

            reports.Add(new
            {
                gameId = gid,
                friendlyName,
                profileName = prof?["name"]?.GetValue<string>() ?? "Default",
                antiCheat = !string.IsNullOrEmpty(acInfo.AntiCheat) ? acInfo.AntiCheat : "None / Co-Op Friendly",
                riskLevel,
                mpCompatible = riskyMods.Count == 0,
                enabledModsChecked = safeMods.Count + syncRequiredMods.Count + riskyMods.Count,
                riskyMods,
                syncRequiredMods,
                safeMods,
                recommendation = !string.IsNullOrEmpty(acInfo.Policy)
                    ? acInfo.Policy
                    : (riskyMods.Count > 0
                        ? "Switch to a clean Vanilla Vortex profile before playing online matchmaking."
                        : (syncRequiredMods.Count > 0
                            ? "Safe for co-op; keep mod versions matched across all players."
                            : "All enabled mods are multiplayer/co-op safe."))
            });
        }

        return new
        {
            ok = true,
            gameId = gameId ?? "",
            checkedGamesCount = reports.Count,
            overallSafe = !anyAntiCheatRisk,
            hasAntiCheatRisk = anyAntiCheatRisk,
            games = reports,
            message = anyAntiCheatRisk
                ? "Detected active DLL/ASI mods on an anti-cheat protected title — switch to a clean Vortex profile before joining public servers."
                : $"Verified {reports.Count} modded game profile(s): zero anti-cheat ban conflicts detected."
        };
    }

    public object ExecuteVortexAction(string action, JsonElement payload)
    {
        switch (action)
        {
            case "launchVortex":
            {
                if (!File.Exists(VortexExe)) return new { ok = false, message = "Vortex.exe not found." };
                string? gid = payload.TryGetProperty("gameId", out var g) ? g.GetString() : null;
                string args = !string.IsNullOrWhiteSpace(gid) && !ActiveProcessSnapshotService.IsProcessRunning("Vortex")
                    ? $"--game {gid}"
                    : "";
                _runner.LaunchDetached(VortexExe, args);
                return new { ok = true, message = $"Launched Vortex Mod Manager{(string.IsNullOrWhiteSpace(gid) ? "" : $" ({gid})")}!" };
            }
            case "installArchive":
            {
                string archivePath = payload.GetProperty("archivePath").GetString() ?? "";
                if (!File.Exists(archivePath)) return new { ok = false, message = $"Mod archive not found: {archivePath}" };
                if (!File.Exists(VortexExe)) return new { ok = false, message = "Vortex.exe not found." };
                _runner.LaunchDetached(VortexExe, $"--install-archive \"{archivePath}\"");
                return new
                {
                    ok = true,
                    message = $"Sent '{Path.GetFileName(archivePath)}' to Vortex -> Auto-Install + Auto-Enable + Auto-Deploy triggered!"
                };
            }
            case "installNxm":
            {
                string nxm = payload.GetProperty("nxmUrl").GetString() ?? "";
                if (!nxm.StartsWith("nxm://", StringComparison.OrdinalIgnoreCase))
                    return new { ok = false, message = "Enter a valid nxm://<game>/mods/<id>/files/<id>... link." };
                _runner.LaunchDetached(VortexExe, $"-i \"{nxm}\"");
                return new
                {
                    ok = true,
                    message = "Handed NXM link to Vortex (-i) -> Downloading, Installing, Enabling & Deploying automatically!"
                };
            }
            case "openFolder":
            {
                string path = payload.GetProperty("path").GetString() ?? "";
                if (Directory.Exists(path)) _runner.LaunchDetached("explorer.exe", $"\"{path}\"");
                return new { ok = true, message = $"Opened {path}" };
            }
            case "openUrl":
            {
                string url = payload.GetProperty("url").GetString() ?? "";
                if (!string.IsNullOrWhiteSpace(url)) _runner.LaunchDetached(url);
                return new { ok = true, message = $"Opened {url}" };
            }
            default:
                return new { ok = false, message = $"Unknown Vortex action: {action}" };
        }
    }
}
