using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace UltimateControlCenter.Services;

#region Household Multi-Account Models

public sealed class HouseholdProfileEntry
{
    public string Id { get; set; } = "hp_" + Guid.NewGuid().ToString("N")[..8];
    public string DisplayName { get; set; } = "";
    public string Role { get; set; } = "member"; // primary | partner | coop | guest
    public string ColorHue { get; set; } = "cyan";
    public string SteamId64 { get; set; } = "";
    public string SteamAccountName { get; set; } = "";
    public string SteamPersonaName { get; set; } = "";
    public string EpicAccountLabel { get; set; } = "";
    public string GogAccountLabel { get; set; } = "";
    public string DiscordLabel { get; set; } = "";
    public string ControllerPreset { get; set; } = "default";
    public double CoupleTasteWeight { get; set; } = 1.0;
    public bool IncludeInWishlistRadar { get; set; } = true;
}

public sealed class HouseholdProfilesConfig
{
    public bool Enabled { get; set; } = true;
    public string ActiveProfileId { get; set; } = "";
    public bool SwitchSteamAutoLoginOnProfileChange { get; set; } = false; // Opt-in safety toggle!
    public bool ShowDuplicateOwnershipBadges { get; set; } = true;
    public bool ShowProfilePillInTopBar { get; set; } = true;
    public bool AutoApplyCoupleTasteWeight { get; set; } = true;
    public bool AutoApplyControllerPreset { get; set; } = false;
    public List<HouseholdProfileEntry> Profiles { get; set; } = new();
}

public sealed record DiscoveredSteamAccount(
    string SteamId64,
    string AccountName,
    string PersonaName,
    bool MostRecent,
    long Timestamp
);

#endregion

/// <summary>
/// v10.14 Household Multi-Account Switcher (Primary / Partner / Couch Co-Op / Unlimited Friend Profiles).
/// Dynamically discovers local Steam loginusers.vdf, Epic (Legendary/Heroic), and GOG accounts with zero hardcoded personal names.
/// </summary>
public sealed class HouseholdProfilesService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly ProcessRunner _runner;
    private readonly string _cfgPath;
    private readonly Lock _lock = new();
    private HouseholdProfilesConfig _cfg;

    public HouseholdProfilesService(ProcessRunner runner)
    {
        _runner = runner;
        string ccDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter");
        Directory.CreateDirectory(ccDir);
        _cfgPath = Path.Combine(ccDir, "household-profiles.json");
        _cfg = LoadOrSeedConfig();
        _activeProfilesInstance = this;
        RefreshActiveNameStaticLocked();
    }

    private HouseholdProfilesConfig LoadOrSeedConfig()
    {
        try
        {
            if (File.Exists(_cfgPath))
            {
                var loaded = JsonSerializer.Deserialize<HouseholdProfilesConfig>(File.ReadAllText(_cfgPath), JsonOpts);
                if (loaded != null)
                {
                    loaded.Profiles ??= new();
                    if (loaded.Profiles.Count > 0) return loaded;
                }
            }
        }
        catch { }

        var fresh = new HouseholdProfilesConfig { Enabled = true };
        var steamAccts = DiscoverLocalSteamAccounts();
        string[] hues = { "cyan", "pink", "emerald", "amber", "purple" };
        for (int i = 0; i < steamAccts.Count && i < 5; i++)
        {
            var sa = steamAccts[i];
            fresh.Profiles.Add(new HouseholdProfileEntry
            {
                Id = $"hp_steam_{i + 1}",
                DisplayName = !string.IsNullOrWhiteSpace(sa.PersonaName) ? sa.PersonaName : sa.AccountName,
                Role = i == 0 ? "primary" : (i == 1 ? "partner" : "member"),
                ColorHue = hues[i % hues.Length],
                SteamId64 = sa.SteamId64,
                SteamAccountName = sa.AccountName,
                SteamPersonaName = sa.PersonaName,
                CoupleTasteWeight = 1.0,
                IncludeInWishlistRadar = true
            });
        }

        if (fresh.Profiles.Count == 0)
        {
            fresh.Profiles.Add(new HouseholdProfileEntry
            {
                Id = "hp_primary",
                DisplayName = Environment.UserName,
                Role = "primary",
                ColorHue = "cyan"
            });
        }

        // Always offer a merged Couch Co-Op profile
        fresh.Profiles.Add(new HouseholdProfileEntry
        {
            Id = "hp_coop",
            DisplayName = "Couch Co-Op (Merged)",
            Role = "coop",
            ColorHue = "pink",
            ControllerPreset = "dual_coop",
            CoupleTasteWeight = 1.0,
            IncludeInWishlistRadar = false
        });

        fresh.ActiveProfileId = fresh.Profiles[0].Id;
        SaveConfig(fresh);
        return fresh;
    }

    public static volatile string ActiveDisplayNameStatic = "";
    private static HouseholdProfilesService? _activeProfilesInstance;

    public static void SyncPrimaryPartnerNamesGlobal(string? primaryName, string? partnerName)
    {
        var inst = _activeProfilesInstance;
        if (inst == null) return;
        lock (inst._lock)
        {
            bool changed = false;
            if (!string.IsNullOrWhiteSpace(primaryName))
            {
                var p1 = inst._cfg.Profiles.FirstOrDefault(p => p.Role.Equals("primary", StringComparison.OrdinalIgnoreCase)) ?? inst._cfg.Profiles.FirstOrDefault();
                if (p1 != null && !string.Equals(p1.DisplayName, primaryName.Trim(), StringComparison.Ordinal))
                {
                    p1.DisplayName = primaryName.Trim();
                    changed = true;
                }
            }
            if (!string.IsNullOrWhiteSpace(partnerName))
            {
                var p2 = inst._cfg.Profiles.FirstOrDefault(p => p.Role.Equals("partner", StringComparison.OrdinalIgnoreCase));
                if (p2 != null && !string.Equals(p2.DisplayName, partnerName.Trim(), StringComparison.Ordinal))
                {
                    p2.DisplayName = partnerName.Trim();
                    changed = true;
                }
            }
            if (changed)
            {
                inst.SaveConfig();
                inst.RefreshActiveNameStaticLocked();
            }
        }
    }

    private void RefreshActiveNameStaticLocked()
    {
        var act = _cfg.Profiles.FirstOrDefault(p => p.Id == _cfg.ActiveProfileId) ?? _cfg.Profiles.FirstOrDefault();
        if (act != null && !string.IsNullOrWhiteSpace(act.DisplayName))
            ActiveDisplayNameStatic = act.DisplayName;
    }

    private void SaveConfig(HouseholdProfilesConfig? cfg = null)
    {
        _activeProfilesInstance = this;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_cfgPath)!);
            string tmp = _cfgPath + ".tmp";
            var toWrite = cfg ?? _cfg;
            var act = toWrite.Profiles.FirstOrDefault(p => p.Id == toWrite.ActiveProfileId) ?? toWrite.Profiles.FirstOrDefault();
            if (act != null && !string.IsNullOrWhiteSpace(act.DisplayName))
                ActiveDisplayNameStatic = act.DisplayName;
            File.WriteAllText(tmp, JsonSerializer.Serialize(toWrite, JsonOpts), new UTF8Encoding(false));
            File.Move(tmp, _cfgPath, overwrite: true);
        }
        catch { }
    }

    public static List<DiscoveredSteamAccount> ParseSteamLoginUsersVdf(string vdfContent)
    {
        var list = new List<DiscoveredSteamAccount>();
        if (string.IsNullOrWhiteSpace(vdfContent)) return list;

        // Parse top-level "7656119..." { ... } blocks
        var rx = new Regex(@"""(\d{17})""\s*\{([^}]*)\}", RegexOptions.Singleline);
        foreach (Match m in rx.Matches(vdfContent))
        {
            string id = m.Groups[1].Value;
            string body = m.Groups[2].Value;
            string GetField(string key)
            {
                var fm = Regex.Match(body, $@"""{key}""\s*""([^""]*)""", RegexOptions.IgnoreCase);
                return fm.Success ? fm.Groups[1].Value.Trim() : "";
            }
            string acc = GetField("AccountName");
            string per = GetField("PersonaName");
            bool recent = GetField("MostRecent") == "1";
            long.TryParse(GetField("Timestamp"), out long ts);
            if (!string.IsNullOrWhiteSpace(acc) || !string.IsNullOrWhiteSpace(per))
                list.Add(new DiscoveredSteamAccount(id, acc, per, recent, ts));
        }
        return list.OrderByDescending(x => x.MostRecent).ThenByDescending(x => x.Timestamp).ToList();
    }

    public static List<DiscoveredSteamAccount> DiscoverLocalSteamAccounts()
    {
        try
        {
            string steamRoot = UniversalPlatformResolver.ResolveSteamRoot(PcProfileManager.Current.SteamRoot);
            string vdf = Path.Combine(steamRoot, "config", "loginusers.vdf");
            if (!File.Exists(vdf)) return new();
            return ParseSteamLoginUsersVdf(File.ReadAllText(vdf));
        }
        catch { return new(); }
    }

    public static List<string> DiscoverLocalEpicAccounts()
    {
        var found = new List<string>();
        try
        {
            string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string[] candidates =
            {
                Path.Combine(user, @".config\legendary\user.json"),
                Path.Combine(appData, @"heroic\legendaryConfig\legendary\user.json")
            };
            foreach (var p in candidates)
            {
                if (!File.Exists(p)) continue;
                using var doc = JsonDocument.Parse(File.ReadAllText(p));
                string disp = doc.RootElement.TryGetProperty("displayName", out var d) ? (d.GetString() ?? "") : "";
                if (!string.IsNullOrWhiteSpace(disp) && !found.Contains(disp, StringComparer.OrdinalIgnoreCase))
                    found.Add(disp);
            }
        }
        catch { }
        return found;
    }

    private TasteDiscoveryAndSpaceService? _tasteSpace;

    public void AttachTasteSpace(TasteDiscoveryAndSpaceService tasteSpace) => _tasteSpace = tasteSpace;

    public HouseholdProfilesConfig GetRawConfig()
    {
        lock (_lock) return _cfg;
    }

    public object GetState(TasteDiscoveryAndSpaceService? tasteSpace = null, bool forceFullScan = false)
    {
        tasteSpace ??= _tasteSpace;
        HouseholdProfilesConfig snap;
        lock (_lock) snap = _cfg;

        var discoveredSteam = DiscoverLocalSteamAccounts();
        var discoveredEpic = DiscoverLocalEpicAccounts();
        string curSteamAutoLogin = "";
        try
        {
            using var rk = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            curSteamAutoLogin = (rk?.GetValue("AutoLoginUser") as string ?? "").Trim();
        }
        catch { }

        // Build compact ownership summary across launchers without blocking cold-boot TopBar on a 326-game scan
        int steamOwned = 0, epicOwned = 0, gogOwned = 0, drmFreeOwned = 0;
        var multiSourceDuplicates = new List<object>();
        if (tasteSpace != null)
        {
            try
            {
                var games = forceFullScan ? tasteSpace.GetEnrichedGames(false) : tasteSpace.TryGetCachedEnrichedGamesFast();
                if (games != null)
                {
                    var gamePairs = games.Select(g => (
                        Name: g["name"]?.ToString() ?? "",
                        Source: g["source"]?.ToString() ?? ""
                    )).ToList();
                    foreach (var g in gamePairs)
                    {
                        string src = g.Source.ToLowerInvariant();
                        if (src.Contains("steam")) steamOwned++;
                        else if (src.Contains("epic")) epicOwned++;
                        else if (src.Contains("gog")) gogOwned++;
                        else drmFreeOwned++;
                    }
                    multiSourceDuplicates = gamePairs
                        .GroupBy(g => Regex.Replace(g.Name.ToLowerInvariant(), @"[^a-z0-9]", ""))
                        .Where(grp => grp.Key.Length >= 3 && grp.Select(x => x.Source).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
                        .Take(25)
                        .Select(grp => (object)new
                        {
                            title = grp.First().Name,
                            sources = grp.Select(x => x.Source).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                        })
                        .ToList();
                }
            }
            catch { }
        }

        var active = snap.Profiles.FirstOrDefault(p => p.Id == snap.ActiveProfileId) ?? snap.Profiles.FirstOrDefault();

        return new
        {
            ok = true,
            enabled = snap.Enabled,
            activeProfileId = active?.Id ?? "",
            activeProfile = active,
            switchSteamAutoLoginOnProfileChange = snap.SwitchSteamAutoLoginOnProfileChange,
            showDuplicateOwnershipBadges = snap.ShowDuplicateOwnershipBadges,
            showProfilePillInTopBar = snap.ShowProfilePillInTopBar,
            autoApplyCoupleTasteWeight = snap.AutoApplyCoupleTasteWeight,
            autoApplyControllerPreset = snap.AutoApplyControllerPreset,
            currentWindowsSteamAutoLogin = curSteamAutoLogin,
            profiles = snap.Profiles,
            discoveredSteamAccounts = discoveredSteam,
            discoveredEpicAccounts = discoveredEpic,
            ownershipSummary = new { steamOwned, epicOwned, gogOwned, drmFreeOwned, multiSourceDuplicateCount = multiSourceDuplicates.Count },
            multiSourceDuplicates
        };
    }

    public object UpdateSettings(JsonElement body)
    {
        lock (_lock)
        {
            if (body.TryGetProperty("enabled", out var en) && en.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.Enabled = en.GetBoolean();
            if (body.TryGetProperty("switchSteamAutoLoginOnProfileChange", out var sw) && sw.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.SwitchSteamAutoLoginOnProfileChange = sw.GetBoolean();
            if (body.TryGetProperty("showDuplicateOwnershipBadges", out var dup) && dup.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.ShowDuplicateOwnershipBadges = dup.GetBoolean();
            if (body.TryGetProperty("showProfilePillInTopBar", out var pill) && pill.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.ShowProfilePillInTopBar = pill.GetBoolean();
            if (body.TryGetProperty("autoApplyCoupleTasteWeight", out var tw) && tw.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.AutoApplyCoupleTasteWeight = tw.GetBoolean();
            if (body.TryGetProperty("autoApplyControllerPreset", out var cp) && cp.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.AutoApplyControllerPreset = cp.GetBoolean();
            SaveConfig();
        }
        return GetState();
    }

    public object UpsertProfile(JsonElement body)
    {
        string id = body.TryGetProperty("id", out var iEl) ? (iEl.GetString() ?? "").Trim() : "";
        string name = body.TryGetProperty("displayName", out var nEl) ? (nEl.GetString() ?? "").Trim() : "";
        if (string.IsNullOrWhiteSpace(name)) return new { ok = false, message = "Profile display name is required." };

        lock (_lock)
        {
            var p = !string.IsNullOrEmpty(id) ? _cfg.Profiles.FirstOrDefault(x => x.Id == id) : null;
            if (p == null)
            {
                p = new HouseholdProfileEntry { Id = "hp_" + Guid.NewGuid().ToString("N")[..8] };
                _cfg.Profiles.Add(p);
            }
            p.DisplayName = name;
            if (body.TryGetProperty("role", out var rEl) && rEl.ValueKind == JsonValueKind.String) p.Role = (rEl.GetString() ?? "member").Trim();
            if (body.TryGetProperty("colorHue", out var cEl) && cEl.ValueKind == JsonValueKind.String) p.ColorHue = (cEl.GetString() ?? "cyan").Trim();
            if (body.TryGetProperty("steamId64", out var sEl) && sEl.ValueKind == JsonValueKind.String) p.SteamId64 = (sEl.GetString() ?? "").Trim();
            if (body.TryGetProperty("steamAccountName", out var saEl) && saEl.ValueKind == JsonValueKind.String) p.SteamAccountName = (saEl.GetString() ?? "").Trim();
            if (body.TryGetProperty("steamPersonaName", out var spEl) && spEl.ValueKind == JsonValueKind.String) p.SteamPersonaName = (spEl.GetString() ?? "").Trim();
            if (body.TryGetProperty("epicAccountLabel", out var epEl) && epEl.ValueKind == JsonValueKind.String) p.EpicAccountLabel = (epEl.GetString() ?? "").Trim();
            if (body.TryGetProperty("gogAccountLabel", out var gEl) && gEl.ValueKind == JsonValueKind.String) p.GogAccountLabel = (gEl.GetString() ?? "").Trim();
            if (body.TryGetProperty("discordLabel", out var dEl) && dEl.ValueKind == JsonValueKind.String) p.DiscordLabel = (dEl.GetString() ?? "").Trim();
            if (body.TryGetProperty("controllerPreset", out var cpEl) && cpEl.ValueKind == JsonValueKind.String) p.ControllerPreset = (cpEl.GetString() ?? "default").Trim();
            if (body.TryGetProperty("coupleTasteWeight", out var wEl) && wEl.ValueKind == JsonValueKind.Number) p.CoupleTasteWeight = Math.Clamp(wEl.GetDouble(), 0.0, 2.0);
            if (body.TryGetProperty("includeInWishlistRadar", out var iwEl) && iwEl.ValueKind is JsonValueKind.True or JsonValueKind.False) p.IncludeInWishlistRadar = iwEl.GetBoolean();
            SaveConfig();
        }
        return GetState();
    }

    public object DeleteProfile(string id)
    {
        lock (_lock)
        {
            if (_cfg.Profiles.Count <= 1) return new { ok = false, message = "At least one household profile must remain." };
            int removed = _cfg.Profiles.RemoveAll(p => p.Id == id);
            if (removed == 0) return new { ok = false, message = "Profile not found." };
            if (_cfg.ActiveProfileId == id) _cfg.ActiveProfileId = _cfg.Profiles[0].Id;
            SaveConfig();
        }
        return GetState();
    }

    public object SwitchActiveProfile(string profileId, bool? forceSwitchSteamAutoLogin = null)
    {
        HouseholdProfileEntry? target;
        bool doSteamSwitch;
        lock (_lock)
        {
            target = _cfg.Profiles.FirstOrDefault(p => p.Id == profileId);
            if (target == null) return new { ok = false, message = $"Unknown profile id: {profileId}" };
            _cfg.ActiveProfileId = target.Id;
            doSteamSwitch = forceSwitchSteamAutoLogin ?? _cfg.SwitchSteamAutoLoginOnProfileChange;
            SaveConfig();
        }

        string steamNote = "";
        if (!string.IsNullOrWhiteSpace(target.SteamId64))
        {
            string id3 = PcProfileManager.NormalizeSteamUserIdToId3(target.SteamId64);
            if (!string.IsNullOrWhiteSpace(id3))
            {
                PcProfileManager.Current.ActiveSteamUserId = id3;
                PcProfileManager.Save(PcProfileManager.Current);
            }
        }

        if (doSteamSwitch && !string.IsNullOrWhiteSpace(target.SteamAccountName))
        {
            try
            {
                using var rk = Registry.CurrentUser.CreateSubKey(@"Software\Valve\Steam");
                string prev = (rk.GetValue("AutoLoginUser") as string ?? "").Trim();
                rk.SetValue("AutoLoginUser", target.SteamAccountName, RegistryValueKind.String);
                rk.SetValue("RememberPassword", 1, RegistryValueKind.DWord);
                steamNote = $" Updated Steam AutoLoginUser '{prev}' -> '{target.SteamAccountName}' (takes effect next Steam launch).";
                FlightRecorder.RecordEvent("HouseholdProfiles", "SwitchSteamAccount", $"Switched AutoLoginUser to {target.SteamAccountName}");
            }
            catch (Exception ex)
            {
                steamNote = $" Could not update Steam AutoLoginUser: {ex.Message}";
            }
        }

        _runner.Log("Household Profiles", $"Active household profile switched to '{target.DisplayName}' ({target.Role}).{steamNote}");
        return new
        {
            ok = true,
            activeProfile = target,
            message = $"Switched active profile to {target.DisplayName}.{steamNote}",
            state = GetState()
        };
    }

    public List<(string Label, string SteamId64)> GetConfiguredWishlistSteamIds()
    {
        lock (_lock)
        {
            return _cfg.Profiles
                .Where(p => p.IncludeInWishlistRadar && !string.IsNullOrWhiteSpace(p.SteamId64))
                .Select(p => (p.DisplayName, p.SteamId64))
                .DistinctBy(x => x.SteamId64)
                .ToList();
        }
    }
}
