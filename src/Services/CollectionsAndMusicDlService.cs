using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace UltimateControlCenter.Services;

public sealed class CollectionItemRef
{
    public string Domain { get; set; } = "music"; // music | game | film | tv
    public string ItemId { get; set; } = "";
    public string ExperienceKey { get; set; } = "";

    internal bool Matches(string domain, string id, string key) =>
        Domain.Equals(domain, StringComparison.OrdinalIgnoreCase) &&
        (domain == "music" && !string.IsNullOrEmpty(ExperienceKey) && !string.IsNullOrEmpty(key)
            ? ExperienceKey.Equals(key, StringComparison.Ordinal)
            : ItemId.Equals(id, StringComparison.OrdinalIgnoreCase));

    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public string CoverUrl { get; set; } = "";
    public string Source { get; set; } = ""; // local | ost | online | steam | film | tv
    public string QueryOrPath { get; set; } = "";
    public int TrackIndex { get; set; } = -1;
    public int DurationSec { get; set; }
    public string AddedAt { get; set; } = "";
}

public sealed class UserCollection
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Domain { get; set; } = "mixed"; // music | game | film | tv | mixed
    public string Color { get; set; } = "indigo";
    public string Description { get; set; } = "";
    public string CoverUrl { get; set; } = "";
    public string CreatedAt { get; set; } = "";
    public string UpdatedAt { get; set; } = "";
    public List<CollectionItemRef> Items { get; set; } = new();
}

public sealed class LibrarySavedItem
{
    public string Id { get; set; } = "";
    public string Domain { get; set; } = "game"; // game | film | tv | music
    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public string Year { get; set; } = "";
    public string CoverUrl { get; set; } = "";
    public string Source { get; set; } = "";
    public string SourceId { get; set; } = "";
    public string SourceUrl { get; set; } = "";
    public string ImdbId { get; set; } = "";
    public double Rating { get; set; }
    public int MetacriticScore { get; set; }
    public List<string> Genres { get; set; } = new();
    public int DurationSec { get; set; }
    public int TrackCount { get; set; }
    public bool IsAlbum { get; set; }
    public string AddedAt { get; set; } = "";
}

public sealed class UserCollectionsStore
{
    public List<UserCollection> Collections { get; set; } = new();
    public List<string> Labels { get; set; } = new();
    public Dictionary<string, List<string>> ItemLabels { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> ExtraLibraryDirs { get; set; } = new();
    public List<LibrarySavedItem> LibraryItems { get; set; } = new();
    public bool? UseSponsorBlockMusicClean { get; set; } = true;
}

public sealed class LocalMusicTrack
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "Singles";
    public string Format { get; set; } = "";
    public string Quality { get; set; } = "";
    public string FilePath { get; set; } = "";
    public string InstrumentalPath { get; set; } = "";
    public string CoverPath { get; set; } = "";
    public string SourceUrl { get; set; } = "";
    public int DurationSec { get; set; }
    public double SizeMb { get; set; }
    public string DownloadedAt { get; set; } = "";
    public long DownloadedTs { get; set; }
    public bool IsExternalFolder { get; set; }
}

public sealed class MusicDownloadJob
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
    public string QueryOrUrl { get; set; } = "";
    public string Quality { get; set; } = "flac";
    public string QualityLabel { get; set; } = "FLAC Lossless";
    public bool IsAlbum { get; set; }
    public string State { get; set; } = "queued"; // queued | downloading | converting | paused | completed | failed | cancelled
    public double Pct { get; set; }
    public int Priority { get; set; } = 0;
    public string AlbumId { get; set; } = "";
    public string CoverUrl { get; set; } = "";
    public string Speed { get; set; } = "";
    public string CurrentTrack { get; set; } = "";
    public int CompletedTracks { get; set; }
    public int TotalTracks { get; set; } = 1;
    public string SaveDir { get; set; } = "";
    public string TargetCollectionId { get; set; } = "";
    public string Error { get; set; } = "";
    public List<string> AddedTrackIds { get; set; } = new();
    public DateTime StartedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? FinishedUtc { get; set; }
}

public sealed partial class CollectionsAndMusicDlService
{
    private readonly ProcessRunner _runner;
    private MetadataEnrichmentService? _metaEnrich;
    private readonly SemaphoreSlim _autoBpmGate = new(1, 1);
    private readonly Lock _storeLock = new();

    private void QueueBackgroundTrackAnalysis(string artist, string title, string filePath)
    {
        if (_metaEnrich == null || string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;
        _ = Task.Run(async () =>
        {
            await _autoBpmGate.WaitAsync();
            try
            {
                var enriched = await _metaEnrich.EnrichSingleMusicAsync(artist, title, filePath);
                if (enriched != null)
                {
                    lock (_libLock) _cachedTracks = null;
                    _runner.Log("Audio Analyzer", $"Auto-tagged BPM / Key / Mood & metadata for '{artist} — {title}'");
                }
            }
            catch { }
            finally
            {
                _autoBpmGate.Release();
            }
        });
    }
    private readonly Lock _libLock = new();

    public void AttachMetadataEnrichment(MetadataEnrichmentService svc) => _metaEnrich = svc;
    internal static string EditionKey(string album,string file)=>
        CinemaAndSystemService.AvKey("album",(Path.GetDirectoryName(file)??"")+"|"+album);
    public List<LocalMusicTrack> GetRawLocalTracks() => GetLocalLibrary(false);
    public void InvalidateLocalTracksCache()
    {
        lock (_libLock) { _cachedTracks = null; }
    }

    private readonly string _storePath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "user-collections.json");
    private readonly string _uiPrefsPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "user-ui-prefs.json");
    private UserCollectionsStore _store = new();
    private List<LocalMusicTrack>? _cachedTracks;

    private readonly ConcurrentDictionary<string, MusicDownloadJob> _jobs = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _ctsMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pauseJobs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _jobsHistLock = new();
    private string MusicJobsPath => Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "music-download-history.json");
    private readonly ConcurrentDictionary<string, (string Url, DateTime ExpiresUtc)> _onlineUrlCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _dlSemaphore = new(3, 3);

    private static readonly HttpClient Http = DohResilientNetwork.CreateResilientHttpClient(TimeSpan.FromSeconds(12));
    private static int _ytDlpSelfHealedThisSession;
    private static readonly HashSet<string> AudioExts = new(StringComparer.OrdinalIgnoreCase) { ".flac", ".wav", ".mp3", ".m4a", ".opus", ".ogg", ".aac", ".wma" };
    private static readonly HashSet<string> ValidColors = new(StringComparer.OrdinalIgnoreCase)
        { "cyan", "sky", "emerald", "amber", "gold", "copper", "lime", "teal", "indigo", "purple", "violet", "pink", "rose", "crimson" };

    static CollectionsAndMusicDlService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd(AppVersionInfo.UserAgent);
    }

    public CollectionsAndMusicDlService(ProcessRunner runner)
    {
        _runner = runner;
        LoadStore();
        LoadMusicJobsHistory();
    }

    private void LoadMusicJobsHistory()
    {
        try
        {
            var list = AtomicJsonStore.ReadJsonOrDefault(MusicJobsPath, null, () => new List<MusicDownloadJob>());
            foreach (var j in list.Take(100))
            {
                if (string.IsNullOrWhiteSpace(j.Id)) continue;
                if (j.State is "downloading" or "converting" or "queued") j.State = "paused";
                j.Speed = "";
                _jobs[j.Id] = j;
            }
        }
        catch { }
    }

    private void SaveMusicJobsHistory()
    {
        lock (_jobsHistLock)
        {
            try
            {
                var snap = _jobs.Values.OrderByDescending(j => j.StartedUtc).Take(100).ToList();
                AtomicJsonStore.WriteJson(MusicJobsPath, snap, UccJson.Indented);
            }
            catch { }
        }
    }

    public string LibraryRootDir
    {
        get
        {
            string root = !string.IsNullOrWhiteSpace(PcProfileManager.Current.MusicLibraryDir)
                ? PcProfileManager.Current.MusicLibraryDir
                : PcProfileManager.PortableIsolatedMode
                    ? Path.Combine(ProcessRunner.GameToolsDir, "MusicLibrary")
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "UCC Library");
            try { Directory.CreateDirectory(root); } catch { }
            return root;
        }
    }

    // ========================= 1. COLLECTIONS / CUSTOM ALBUMS / LABELS =========================

    private void LoadStore()
    {
        lock (_storeLock)
        {
            try
            {
                string? raw = AtomicJsonStore.ReadTextOrRecoverPrev(_storePath);
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    var loaded = JsonSerializer.Deserialize<UserCollectionsStore>(raw);
                    if (loaded != null)
                    {
                        loaded.Collections ??= new();
                        loaded.Labels ??= new();
                        loaded.ItemLabels = new Dictionary<string, List<string>>(loaded.ItemLabels ?? new(), StringComparer.OrdinalIgnoreCase);
                        loaded.ExtraLibraryDirs ??= new();
                        loaded.LibraryItems ??= new();
                        _store = loaded;
                        return;
                    }
                }
            }
            catch { }
            _store = new UserCollectionsStore();
        }
    }

    private void SaveStoreLocked()
    {
        try
        {
            AtomicJsonStore.WriteJson(_storePath, _store, UccJson.Indented);
        }
        catch { }
    }

    public object GetCollectionsSnapshot()
    {
        lock (_storeLock)
        {
            return new
            {
                ok = true,
                collections = _store.Collections.OrderByDescending(c => c.UpdatedAt).ToList(),
                labels = _store.Labels.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
                itemLabels = _store.ItemLabels
            };
        }
    }

    public object SaveCollection(JsonElement body)
    {
        string id = body.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "").Trim() : "";
        string name = body.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "").Trim() : "";
        if (string.IsNullOrWhiteSpace(name))
            return new { ok = false, message = "Collection / album name is required." };

        string domain = body.TryGetProperty("domain", out var dEl) ? (dEl.GetString() ?? "mixed").ToLowerInvariant() : "mixed";
        if (domain is not ("music" or "game" or "film" or "tv" or "mixed")) domain = "mixed";
        string color = body.TryGetProperty("color", out var cEl) ? (cEl.GetString() ?? "indigo").ToLowerInvariant() : "indigo";
        if (!ValidColors.Contains(color)) color = "indigo";
        string desc = body.TryGetProperty("description", out var dsEl) ? (dsEl.GetString() ?? "").Trim() : "";
        string cover = body.TryGetProperty("coverUrl", out var cvEl) ? (cvEl.GetString() ?? "").Trim() : "";
        string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

        lock (_storeLock)
        {
            var col = string.IsNullOrEmpty(id) ? null : _store.Collections.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            bool created = col == null;
            if (col == null)
            {
                col = new UserCollection
                {
                    Id = "col_" + Guid.NewGuid().ToString("N")[..10],
                    CreatedAt = now
                };
                _store.Collections.Add(col);
            }
            col.Name = name;
            col.Domain = domain;
            col.Color = color;
            col.Description = desc;
            if (!string.IsNullOrWhiteSpace(cover)) col.CoverUrl = cover;
            col.UpdatedAt = now;
            SaveStoreLocked();
            return new { ok = true, created, collection = col, message = created ? $"Created '{name}'!" : $"Updated '{name}'!" };
        }
    }

    public object DeleteCollection(string id)
    {
        lock (_storeLock)
        {
            int removed = _store.Collections.RemoveAll(c => c.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (removed == 0) return new { ok = false, message = "Collection not found." };
            SaveStoreLocked();
            return new { ok = true, message = "Collection removed (your files & games are untouched)." };
        }
    }

    public object MutateCollectionItem(JsonElement body)
    {
        string colId = body.TryGetProperty("collectionId", out var ci) ? (ci.GetString() ?? "").Trim() : "";
        string action = body.TryGetProperty("action", out var act) ? (act.GetString() ?? "add").ToLowerInvariant() : "add";
        string domain = body.TryGetProperty("domain", out var dEl) ? (dEl.GetString() ?? "music").ToLowerInvariant() : "music";
        string itemId = body.TryGetProperty("itemId", out var ii) ? (ii.GetString() ?? "").Trim() : "";

        if (string.IsNullOrWhiteSpace(colId))
            return new { ok = false, message = "Missing collectionId." };

        lock (_storeLock)
        {
            var col = _store.Collections.FirstOrDefault(c => c.Id.Equals(colId, StringComparison.OrdinalIgnoreCase));
            if (col == null) return new { ok = false, message = "Collection not found." };

            if (action == "clear")
            {
                int prev = col.Items.Count;
                col.Items.Clear();
                col.UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                SaveStoreLocked();
                return new { ok = true, collection = col, cleared = prev, message = $"Cleared {prev} item(s) from '{col.Name}' (media files untouched)." };
            }
            if (action == "sort")
            {
                string sortBy = body.TryGetProperty("sortBy", out var sb) ? (sb.GetString() ?? "title").ToLowerInvariant() : "title";
                col.Items = sortBy switch
                {
                    "domain" => col.Items.OrderBy(x => x.Domain, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Title, StringComparer.OrdinalIgnoreCase).ToList(),
                    "added" => col.Items.OrderByDescending(x => x.AddedAt, StringComparer.OrdinalIgnoreCase).ToList(),
                    _ => col.Items.OrderBy(x => x.Title, StringComparer.OrdinalIgnoreCase).ToList()
                };
                col.UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                SaveStoreLocked();
                return new { ok = true, collection = col, message = $"Sorted '{col.Name}' by {sortBy}." };
            }

            if (string.IsNullOrWhiteSpace(itemId))
                return new { ok = false, message = "Missing itemId." };

            string experienceKey = "";
            if (domain == "music" && body.TryGetProperty("experienceKey", out var keyEl) && keyEl.ValueKind != JsonValueKind.Null)
            {
                if (keyEl.ValueKind != JsonValueKind.String)
                    return new { ok = false, message = "Invalid recording identifier. Select the track again." };
                experienceKey = (keyEl.GetString() ?? "").Trim().ToLowerInvariant();
                if (experienceKey.Length != 0 && (experienceKey.Length != 30 || !experienceKey.StartsWith("music-", StringComparison.Ordinal)
                    || !experienceKey.Skip(6).All(char.IsAsciiHexDigit)))
                    return new { ok = false, message = "Invalid recording identifier. Select the track again." };
            }
            bool Matches(CollectionItemRef item) => item.Matches(domain, itemId, experienceKey);
            if (domain == "music" && col.Items.Count(Matches) > 1)
                return new { ok = false, message = "Several recordings match. Refresh and select a specific recording." };

            if (action == "remove")
            {
                col.Items.RemoveAll(Matches);
                col.UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                SaveStoreLocked();
                return new { ok = true, collection = col, message = $"Removed from '{col.Name}'." };
            }
            if (action is "up" or "down")
            {
                int idx = col.Items.FindIndex(Matches);
                if (idx >= 0)
                {
                    int target = action == "up" ? idx - 1 : idx + 1;
                    if (target >= 0 && target < col.Items.Count)
                    {
                        (col.Items[idx], col.Items[target]) = (col.Items[target], col.Items[idx]);
                        col.UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                        SaveStoreLocked();
                    }
                }
                return new { ok = true, collection = col, message = "Reordered." };
            }

            // add (dedupe)
            var existing = col.Items.FirstOrDefault(Matches);
            if (existing != null)
                return new { ok = true, collection = col, alreadyExists = true, message = $"Already inside '{col.Name}'." };

            string title = body.TryGetProperty("title", out var tEl) ? (tEl.GetString() ?? itemId) : itemId;
            string subtitle = body.TryGetProperty("subtitle", out var sEl) ? (sEl.GetString() ?? "") : "";
            string cover = body.TryGetProperty("coverUrl", out var cvEl) ? (cvEl.GetString() ?? "") : "";
            string source = body.TryGetProperty("source", out var srEl) ? (srEl.GetString() ?? domain) : domain;
            string queryOrPath = body.TryGetProperty("queryOrPath", out var qpEl) ? (qpEl.GetString() ?? "") : "";
            int trackIndex = body.TryGetProperty("trackIndex", out var tiEl) && tiEl.ValueKind == JsonValueKind.Number ? tiEl.GetInt32() : -1;
            int durSec = body.TryGetProperty("durationSec", out var duEl) && duEl.ValueKind == JsonValueKind.Number ? duEl.GetInt32() : 0;

            var newItem = new CollectionItemRef
            {
                Domain = domain,
                ItemId = itemId,
                ExperienceKey = experienceKey,
                Title = title,
                Subtitle = subtitle,
                CoverUrl = cover,
                Source = source,
                QueryOrPath = queryOrPath,
                TrackIndex = trackIndex,
                DurationSec = durSec,
                AddedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
            };
            col.Items.Add(newItem);
            if (string.IsNullOrWhiteSpace(col.CoverUrl) && !string.IsNullOrWhiteSpace(cover))
                col.CoverUrl = cover;
            col.UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            SaveStoreLocked();
            return new { ok = true, collection = col, message = $"Added '{title}' to '{col.Name}'!" };
        }
    }

    public object MutateItemLabel(JsonElement body)
    {
        string domain = body.TryGetProperty("domain", out var dEl) ? (dEl.GetString() ?? "").ToLowerInvariant() : "";
        string itemId = body.TryGetProperty("itemId", out var iEl) ? (iEl.GetString() ?? "").Trim() : "";
        string label = body.TryGetProperty("label", out var lEl) ? (lEl.GetString() ?? "").Trim() : "";
        string action = body.TryGetProperty("action", out var aEl) ? (aEl.GetString() ?? "add").ToLowerInvariant() : "add";

        if (action == "delete_global" && !string.IsNullOrWhiteSpace(label))
        {
            lock (_storeLock)
            {
                _store.Labels.RemoveAll(x => x.Equals(label, StringComparison.OrdinalIgnoreCase));
                foreach (var k in _store.ItemLabels.Keys.ToList())
                {
                    _store.ItemLabels[k].RemoveAll(x => x.Equals(label, StringComparison.OrdinalIgnoreCase));
                    if (_store.ItemLabels[k].Count == 0) _store.ItemLabels.Remove(k);
                }
                SaveStoreLocked();
                return new { ok = true, labels = _store.Labels, message = $"Deleted label '{label}'." };
            }
        }

        if (string.IsNullOrWhiteSpace(domain) || string.IsNullOrWhiteSpace(itemId) || string.IsNullOrWhiteSpace(label))
            return new { ok = false, message = "Missing domain, itemId, or label." };

        string key = $"{domain}:{itemId}";
        lock (_storeLock)
        {
            if (!_store.ItemLabels.TryGetValue(key, out var list))
                list = _store.ItemLabels[key] = new List<string>();

            if (action == "remove")
            {
                list.RemoveAll(x => x.Equals(label, StringComparison.OrdinalIgnoreCase));
                if (list.Count == 0) _store.ItemLabels.Remove(key);
                SaveStoreLocked();
                return new { ok = true, itemLabels = list, message = $"Removed label '{label}'." };
            }

            if (!list.Any(x => x.Equals(label, StringComparison.OrdinalIgnoreCase)))
                list.Add(label);
            if (!_store.Labels.Any(x => x.Equals(label, StringComparison.OrdinalIgnoreCase)))
                _store.Labels.Add(label);
            SaveStoreLocked();
            return new { ok = true, itemLabels = list, labels = _store.Labels, message = $"Labeled '{label}'!" };
        }
    }

    // ========================= 1B. HYDRA-STYLE SAVED LIBRARY (ALL 4 DOMAINS) =========================

    public object GetSavedLibrary(string? domain = null)
    {
        lock (_storeLock)
        {
            var items = _store.LibraryItems.AsEnumerable();
            if (!string.IsNullOrWhiteSpace(domain))
                items = items.Where(x => x.Domain.Equals(domain, StringComparison.OrdinalIgnoreCase));
            var list = items.OrderByDescending(x => x.AddedAt).ToList();
            return new { ok = true, count = list.Count, items = list };
        }
    }

    public object SaveLibraryItem(JsonElement body)
    {
        string domain = body.TryGetProperty("domain", out var dEl) ? (dEl.GetString() ?? "").ToLowerInvariant() : "";
        string id = body.TryGetProperty("id", out var iEl) ? (iEl.GetString() ?? "").Trim() : "";
        string title = body.TryGetProperty("title", out var tEl) ? (tEl.GetString() ?? "").Trim() : "";
        if (domain is not ("game" or "film" or "tv" or "music") || string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title))
            return new { ok = false, message = "Valid domain, id, and title are required." };

        string subtitle = body.TryGetProperty("subtitle", out var sEl) ? (sEl.GetString() ?? "").Trim() : "";
        string year = body.TryGetProperty("year", out var yEl) ? yEl.ToString().Trim('"') : "";
        string coverUrl = body.TryGetProperty("coverUrl", out var cEl) ? (cEl.GetString() ?? "").Trim() : "";
        string source = body.TryGetProperty("source", out var srEl) ? (srEl.GetString() ?? "").Trim() : "";
        string sourceId = body.TryGetProperty("sourceId", out var sidEl) ? (sidEl.GetString() ?? "").Trim() : "";
        string sourceUrl = body.TryGetProperty("sourceUrl", out var suEl) ? (suEl.GetString() ?? "").Trim() : "";
        string imdbId = body.TryGetProperty("imdbId", out var imEl) ? (imEl.GetString() ?? "").Trim() : "";
        double rating = body.TryGetProperty("rating", out var rEl) && rEl.ValueKind == JsonValueKind.Number ? rEl.GetDouble() : 0;
        int mc = body.TryGetProperty("metacriticScore", out var mEl) && mEl.ValueKind == JsonValueKind.Number ? mEl.GetInt32() : 0;
        int durSec = body.TryGetProperty("durationSec", out var duEl) && duEl.ValueKind == JsonValueKind.Number ? duEl.GetInt32() : 0;
        int trCount = body.TryGetProperty("trackCount", out var tcEl) && tcEl.ValueKind == JsonValueKind.Number ? tcEl.GetInt32() : 0;
        bool isAlbum = body.TryGetProperty("isAlbum", out var iaEl) && iaEl.ValueKind == JsonValueKind.True;
        var genres = new List<string>();
        if (body.TryGetProperty("genres", out var gArr) && gArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var g in gArr.EnumerateArray())
            {
                var gs = g.GetString();
                if (!string.IsNullOrWhiteSpace(gs)) genres.Add(gs);
            }
        }

        lock (_storeLock)
        {
            var existing = _store.LibraryItems.FirstOrDefault(x => x.Domain.Equals(domain, StringComparison.OrdinalIgnoreCase) && x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            bool added = existing == null;
            if (existing == null)
            {
                existing = new LibrarySavedItem { Domain = domain, Id = id, AddedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") };
                _store.LibraryItems.Add(existing);
            }
            existing.Title = title;
            existing.Subtitle = subtitle;
            existing.Year = year;
            if (!string.IsNullOrWhiteSpace(coverUrl)) existing.CoverUrl = coverUrl;
            existing.Source = source;
            existing.SourceId = sourceId;
            existing.SourceUrl = sourceUrl;
            existing.ImdbId = imdbId;
            if (rating > 0) existing.Rating = rating;
            if (mc > 0) existing.MetacriticScore = mc;
            if (genres.Count > 0) existing.Genres = genres;
            if (durSec > 0) existing.DurationSec = durSec;
            if (trCount > 0) existing.TrackCount = trCount;
            existing.IsAlbum = isAlbum;
            SaveStoreLocked();
            return new { ok = true, added, item = existing, message = added ? $"Added '{title}' to your {domain.ToUpperInvariant()} Library!" : $"Updated '{title}' in Library." };
        }
    }

    public object RemoveLibraryItem(string domain, string id)
    {
        lock (_storeLock)
        {
            int removed = _store.LibraryItems.RemoveAll(x => x.Domain.Equals(domain, StringComparison.OrdinalIgnoreCase) && x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (removed == 0) return new { ok = false, message = "Item not found in saved library." };
            SaveStoreLocked();
            return new { ok = true, message = "Removed from Library (downloaded files untouched)." };
        }
    }

    // ========================= 1C. DISK-BACKED UI PREFS & 1-CLICK BACKUP/RESTORE =========================

    public JsonObject GetUiPrefs()
    {
        lock (_storeLock)
        {
            try
            {
                if (File.Exists(_uiPrefsPath))
                {
                    var node = JsonNode.Parse(File.ReadAllText(_uiPrefsPath)) as JsonObject;
                    if (node != null) return node;
                }
            }
            catch { }
            return new JsonObject();
        }
    }

    public object SaveUiPrefs(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object)
            return new { ok = false, message = "Invalid prefs payload." };
        lock (_storeLock)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_uiPrefsPath)!);
                File.WriteAllText(_uiPrefsPath, JsonSerializer.Serialize(body, UccJson.Indented), new UTF8Encoding(false));
                return new { ok = true };
            }
            catch (Exception ex) { return new { ok = false, message = ex.Message }; }
        }
    }

    public object ExportUserDataBundle()
    {
        lock (_storeLock)
        {
            return new
            {
                ok = true,
                schema = "ucc-user-backup-v1",
                exportedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                collectionsStore = _store,
                uiPrefs = GetUiPrefs()
            };
        }
    }

    public object ImportUserDataBundle(JsonElement body)
    {
        lock (_storeLock)
        {
            try
            {
                bool mergeMode = body.TryGetProperty("merge", out var mgEl) && mgEl.ValueKind == JsonValueKind.True;
                if (body.TryGetProperty("collectionsStore", out var csEl) && csEl.ValueKind == JsonValueKind.Object)
                {
                    var loaded = JsonSerializer.Deserialize<UserCollectionsStore>(
                        csEl.GetRawText(),
                        UccJson.CaseInsensitive);
                    if (loaded != null)
                    {
                        loaded.Collections ??= new();
                        loaded.Labels ??= new();
                        loaded.ItemLabels = new Dictionary<string, List<string>>(loaded.ItemLabels ?? new(), StringComparer.OrdinalIgnoreCase);
                        loaded.ExtraLibraryDirs ??= new();
                        loaded.LibraryItems ??= new();
                        if (mergeMode)
                        {
                            foreach (var inc in loaded.Collections)
                            {
                                var ex = _store.Collections.FirstOrDefault(c => c.Id.Equals(inc.Id, StringComparison.OrdinalIgnoreCase) || c.Name.Equals(inc.Name, StringComparison.OrdinalIgnoreCase));
                                if (ex == null) _store.Collections.Add(inc);
                                else
                                {
                                    foreach (var it in inc.Items ?? new())
                                        if (!ex.Items.Any(x => x.Domain.Equals(it.Domain, StringComparison.OrdinalIgnoreCase) && x.ItemId.Equals(it.ItemId, StringComparison.OrdinalIgnoreCase)))
                                            ex.Items.Add(it);
                                }
                            }
                            foreach (var lbl in loaded.Labels)
                                if (!_store.Labels.Contains(lbl, StringComparer.OrdinalIgnoreCase)) _store.Labels.Add(lbl);
                            foreach (var kv in loaded.ItemLabels)
                            {
                                if (!_store.ItemLabels.TryGetValue(kv.Key, out var cur)) _store.ItemLabels[kv.Key] = new List<string>(kv.Value ?? new());
                                else foreach (var l in kv.Value ?? new()) if (!cur.Contains(l, StringComparer.OrdinalIgnoreCase)) cur.Add(l);
                            }
                            foreach (var li in loaded.LibraryItems)
                                if (!_store.LibraryItems.Any(x => x.Domain.Equals(li.Domain, StringComparison.OrdinalIgnoreCase) && x.Id.Equals(li.Id, StringComparison.OrdinalIgnoreCase)))
                                    _store.LibraryItems.Add(li);
                        }
                        else
                        {
                            _store = loaded;
                        }
                        SaveStoreLocked();
                    }
                }
                if (body.TryGetProperty("uiPrefs", out var upEl) && upEl.ValueKind == JsonValueKind.Object)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(_uiPrefsPath)!);
                    File.WriteAllText(_uiPrefsPath, JsonSerializer.Serialize(upEl, UccJson.Indented), new UTF8Encoding(false));
                }
                lock (_libLock) _cachedTracks = null;
                return new
                {
                    ok = true,
                    collectionsCount = _store.Collections.Count,
                    labelsCount = _store.Labels.Count,
                    libraryItemsCount = _store.LibraryItems.Count,
                    message = $"Restored {_store.Collections.Count} collection(s), {_store.Labels.Count} label(s), and {_store.LibraryItems.Count} saved item(s)!"
                };
            }
            catch (Exception ex) { return new { ok = false, message = ex.Message }; }
        }
    }

    // ========================= 2. UNIVERSAL OFFLINE MUSIC LIBRARY =========================

    public List<string> GetExtraLibraryDirs()
    {
        lock (_storeLock) return _store.ExtraLibraryDirs.ToList();
    }

    public static bool IsSafeLibraryFolder(string rawDir)
    {
        if (string.IsNullOrWhiteSpace(rawDir)) return false;
        try
        {
            string full = Path.GetFullPath(rawDir.Trim().Trim('"'));
            if (!Directory.Exists(full)) return false;
            string low = full.TrimEnd('\\').ToLowerInvariant();
            if (low.Length <= 3) return false; // reject bare drive roots like C:\
            string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\').ToLowerInvariant();
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles).TrimEnd('\\').ToLowerInvariant();
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86).TrimEnd('\\').ToLowerInvariant();
            if (low == winDir || low.StartsWith(winDir + "\\") || low == pf || low.StartsWith(pf + "\\") || low == pf86 || low.StartsWith(pf86 + "\\"))
                return false;
            return true;
        }
        catch { return false; }
    }

    public object AddExtraLibraryDir(string rawDir)
    {
        string cleaned = (rawDir ?? "").Trim().Trim('"');
        if (!IsSafeLibraryFolder(cleaned))
            return new { ok = false, message = "Folder must exist and cannot be a drive root or Windows/Program Files system directory." };
        string full = Path.GetFullPath(cleaned);
        lock (_storeLock)
        {
            if (!_store.ExtraLibraryDirs.Any(d => d.Equals(full, StringComparison.OrdinalIgnoreCase)))
            {
                _store.ExtraLibraryDirs.Add(full);
                SaveStoreLocked();
            }
        }
        lock (_libLock) _cachedTracks = null;
        var tracks = GetLocalLibrary(true);
        return new { ok = true, dir = full, extraLibraryDirs = GetExtraLibraryDirs(), trackCount = tracks.Count, message = $"Indexed folder '{full}' in place (no files copied)!" };
    }

    public object RemoveExtraLibraryDir(string rawDir)
    {
        string target = (rawDir ?? "").Trim().Trim('"');
        lock (_storeLock)
        {
            _store.ExtraLibraryDirs.RemoveAll(d => d.Equals(target, StringComparison.OrdinalIgnoreCase));
            SaveStoreLocked();
        }
        lock (_libLock) _cachedTracks = null;
        return new { ok = true, extraLibraryDirs = GetExtraLibraryDirs(), message = $"Removed folder '{target}' from library index (files untouched)." };
    }

    public double GetLibraryFreeSpaceGb()
    {
        try
        {
            string root = Path.GetPathRoot(LibraryRootDir) ?? UniversalPlatformResolver.SystemDriveRoot;
            var di = new DriveInfo(root);
            return Math.Round(di.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0), 1);
        }
        catch { return 0; }
    }

    public List<LocalMusicTrack> GetLocalLibrary(bool rescan = false)
    {
        lock (_libLock)
        {
            if (!rescan && _cachedTracks != null) return _cachedTracks;
            var tracks = new List<LocalMusicTrack>();
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var roots = new List<(string Dir, bool IsExternal)> { (LibraryRootDir, false) };
            foreach (var ed in GetExtraLibraryDirs())
            {
                if (Directory.Exists(ed) && !ed.Equals(LibraryRootDir, StringComparison.OrdinalIgnoreCase))
                    roots.Add((ed, true));
            }

            foreach (var (root, isExternal) in roots)
            {
                if (!Directory.Exists(root)) continue;
                try
                {
                    foreach (var file in EnumerateAudioSafe(root))
                    {
                        if (tracks.Count >= 10000) break;
                        if (!seenPaths.Add(file)) continue;
                        try
                        {
                            var fi = new FileInfo(file);
                            string rel = Path.GetRelativePath(root, file);
                            var parts = rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                            string albumFolder = parts.Length >= 2 ? parts[^2] : (isExternal ? Path.GetFileName(root.TrimEnd('\\')) : "Singles");
                            string artist = parts.Length >= 3 ? parts[^3] : "";
                            string stem = Path.GetFileNameWithoutExtension(file);
                            string title = stem;
                            int dash = stem.IndexOf(" - ", StringComparison.Ordinal);
                            if (dash > 0)
                            {
                                artist = stem[..dash].Trim();
                                title = stem[(dash + 3)..].Trim();
                            }

                            string id = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(file.ToLowerInvariant())))[..12].ToLowerInvariant();
                            string metaPath = Path.ChangeExtension(file, ".meta.json");
                            string coverPath = "";
                            string srcUrl = "";
                            int durSec = 0;
                            string quality = fi.Extension.TrimStart('.').ToUpperInvariant();

                            if (File.Exists(metaPath))
                            {
                                try
                                {
                                    var m = JsonNode.Parse(File.ReadAllText(metaPath));
                                    title = m?["title"]?.GetValue<string>() ?? title;
                                    artist = m?["artist"]?.GetValue<string>() ?? artist;
                                    albumFolder = m?["album"]?.GetValue<string>() ?? albumFolder;
                                    srcUrl = m?["sourceUrl"]?.GetValue<string>() ?? "";
                                    quality = m?["quality"]?.GetValue<string>() ?? quality;
                                    durSec = m?["durationSec"]?.GetValue<int>() ?? 0;
                                }
                                catch { }
                            }

                            bool allowSharedFolderArt = !string.IsNullOrWhiteSpace(albumFolder)
                                && !albumFolder.Equals("Singles", StringComparison.OrdinalIgnoreCase)
                                && !albumFolder.Equals("Downloads", StringComparison.OrdinalIgnoreCase);
                            var coverCandidates = new List<string>
                            {
                                Path.ChangeExtension(file, ".jpg"),
                                Path.ChangeExtension(file, ".jpeg"),
                                Path.ChangeExtension(file, ".png"),
                                Path.ChangeExtension(file, ".webp")
                            };
                            if (allowSharedFolderArt)
                            {
                                coverCandidates.Add(Path.Combine(fi.DirectoryName ?? "", "cover.jpg"));
                                coverCandidates.Add(Path.Combine(fi.DirectoryName ?? "", "folder.jpg"));
                                coverCandidates.Add(Path.Combine(fi.DirectoryName ?? "", "cover.png"));
                            }
                            foreach (var imgCandidate in coverCandidates)
                            {
                                if (!string.IsNullOrEmpty(imgCandidate) && File.Exists(imgCandidate))
                                {
                                    coverPath = imgCandidate;
                                    break;
                                }
                            }

                            string instCandidate = Path.Combine(fi.DirectoryName ?? "", stem + ".instrumental.mp3");
                            string instrumentalPath = File.Exists(instCandidate) ? instCandidate : "";

                            tracks.Add(new LocalMusicTrack
                            {
                                Id = id,
                                Title = title,
                                Artist = artist,
                                Album = string.IsNullOrWhiteSpace(albumFolder) ? "Singles" : albumFolder,
                                Format = fi.Extension.TrimStart('.').ToUpperInvariant(),
                                Quality = quality,
                                FilePath = file,
                                InstrumentalPath = instrumentalPath,
                                CoverPath = coverPath,
                                SourceUrl = srcUrl,
                                DurationSec = durSec,
                                SizeMb = Math.Round(fi.Length / (1024.0 * 1024.0), 2),
                                DownloadedAt = (fi.LastWriteTime > fi.CreationTime ? fi.LastWriteTime : fi.CreationTime).ToString("yyyy-MM-dd HH:mm"),
                                DownloadedTs = Math.Max(new DateTimeOffset(fi.CreationTimeUtc).ToUnixTimeSeconds(), new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeSeconds()),
                                IsExternalFolder = isExternal
                            });
                        }
                        catch { }
                    }
                }
                catch { }
            }
            _cachedTracks = tracks.OrderByDescending(t => t.DownloadedAt).ThenBy(t => t.Album).ThenBy(t => t.Title).ToList();
            return _cachedTracks;
        }
    }

    private static bool IsKaraokeStemSidecar(string filePath) =>
        filePath.EndsWith(".instrumental.mp3", StringComparison.OrdinalIgnoreCase)
        || filePath.EndsWith(".vocals.mp3", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> EnumerateAudioSafe(string root)
    {
        var opts = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, MaxRecursionDepth = 6 };
        foreach (var file in Directory.EnumerateFiles(root, "*.*", opts))
        {
            if (AudioExts.Contains(Path.GetExtension(file)) && !IsKaraokeStemSidecar(file))
                yield return file;
        }
    }

    public object GetLibrarySnapshot(bool rescan = false)
    {
        var tracks = GetLocalLibrary(rescan);
        var incompleteByAlbum = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (Directory.Exists(LibraryRootDir))
            {
                foreach (var dir in Directory.EnumerateDirectories(LibraryRootDir))
                {
                    string albName = Path.GetFullPath(dir);
                    var files = Directory.EnumerateFiles(dir).ToList();
                    var audioStems = files
                        .Where(f => AudioExts.Contains(Path.GetExtension(f)))
                        .Select(f => Path.GetFileNameWithoutExtension(f))
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var orphans = files
                        .Where(f =>
                        {
                            string ext = Path.GetExtension(f).ToLowerInvariant();
                            string stem = Path.GetFileNameWithoutExtension(f);
                            if (ext is ".part" or ".ytdl" or ".temp") return true;
                            if (ext is ".webp" or ".webm" && !audioStems.Contains(stem) && !stem.Equals("cover", StringComparison.OrdinalIgnoreCase)) return true;
                            return false;
                        })
                        .Select(Path.GetFileName)
                        .Where(n => !string.IsNullOrEmpty(n))
                        .Cast<string>()
                        .ToList();
                    if (orphans.Count > 0) incompleteByAlbum[albName] = orphans;
                }
            }
        }
        catch { }

        var albums = tracks
            .GroupBy(t => EditionKey(t.Album,t.FilePath), StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                string? folder = Path.GetDirectoryName(g.First().FilePath);
                incompleteByAlbum.TryGetValue(folder??"", out var inc);
                var firstWithMeta = g.Select(x => _metaEnrich?.GetMusicMetaEntry(x.Artist, x.Title)).FirstOrDefault(m => m != null);
                return new
                {
                    editionKey=g.Key,
                    album = g.First().Album,
                    artist = g.Select(x => x.Artist).FirstOrDefault(a => !string.IsNullOrWhiteSpace(a)) ?? "Local Artist",
                    folderPath = folder ?? "",
                    trackCount = g.Count(),
                    totalMb = Math.Round(g.Sum(x => x.SizeMb), 1),
                    primaryFormat = g.First().Format,
                    isLossless = g.First().Format is "FLAC" or "WAV" or "ALAC" or "AIFF",
                    isExternalFolder = g.Any(x => x.IsExternalFolder),
                    coverTrackId = g.FirstOrDefault(x => !string.IsNullOrEmpty(x.CoverPath))?.Id ?? "",
                    downloadedAt = g.Max(x => x.DownloadedAt) ?? "",
                    downloadedTs = g.Max(x => x.DownloadedTs),
                    incompleteCount = inc?.Count ?? 0,
                    incompleteFiles = inc ?? new List<string>(),
                    bpm = firstWithMeta?["bpm"]?.GetValue<int>() ?? 0,
                    musicalKey = firstWithMeta?["musicalKey"]?.GetValue<string>() ?? "",
                    energy = firstWithMeta?["energy"]?.GetValue<int>() ?? 0,
                    mood = firstWithMeta?["mood"]?.DeepClone() as JsonArray ?? new JsonArray(),
                    trackIds = g.Select(x => x.Id).ToList()
                };
            })
            .OrderBy(a => a.album)
            .ToList();
        var enrichedTracks = tracks.Select(t =>
        {
            var m = _metaEnrich?.GetMusicMetaEntry(t.Artist, t.Title);
            return new
            {
                t.Id,
                t.Title,
                t.Artist,
                t.Album,
                t.Format,
                t.Quality,
                t.FilePath,
                editionKey=EditionKey(t.Album,t.FilePath),
                experienceKey=CinemaAndSystemService.AvKey("music",t.FilePath),
                instrumentalPath = t.InstrumentalPath,
                t.CoverPath,
                t.SourceUrl,
                durationSec = (t.DurationSec > 0 ? t.DurationSec : (m?["durationSec"]?.GetValue<int>() ?? 0)),
                t.SizeMb,
                t.DownloadedAt,
                downloadedTs = t.DownloadedTs,
                t.IsExternalFolder,
                @explicit = m?["explicit"]?.GetValue<string>() ?? "",
                genre = m?["genre"]?.GetValue<string>() ?? "",
                releaseYear = m?["releaseYear"]?.GetValue<int>() ?? 0,
                rank = m?["rank"]?.GetValue<int>() ?? 0,
                codec = m?["codec"]?.GetValue<string>() ?? t.Format,
                sampleRate = m?["sampleRate"]?.GetValue<int>() ?? 0,
                bitDepth = m?["bitDepth"]?.GetValue<int>() ?? 0,
                bitrateKbps = m?["bitrateKbps"]?.GetValue<int>() ?? 0,
                channels = m?["channels"]?.GetValue<int>() ?? 0,
                bpm = m?["bpm"]?.GetValue<int>() ?? 0,
                musicalKey = m?["musicalKey"]?.GetValue<string>() ?? "",
                camelot = m?["camelot"]?.GetValue<string>() ?? "",
                lufs = m?["lufs"]?.GetValue<double>() ?? 0.0,
                introEndSec = m?["introEndSec"]?.GetValue<double>() ?? 0.0,
                outroStartSec = m?["outroStartSec"]?.GetValue<double>() ?? 0.0,
                energy = m?["energy"]?.GetValue<int>() ?? 0,
                mood = m?["mood"]?.DeepClone() as JsonArray ?? new JsonArray(),
                enrichedV2 = m?["enrichedV2"]?.GetValue<bool>() ?? false
            };
        }).ToList();
        return new
        {
            ok = true,
            libraryDir = LibraryRootDir,
            extraLibraryDirs = GetExtraLibraryDirs(),
            freeSpaceGb = GetLibraryFreeSpaceGb(),
            qualityTiers = GetQualityTiers(),
            useSponsorBlockMusicClean = UseSponsorBlockMusicClean,
            ytDlpInstalled = File.Exists(ProcessRunner.YtDlpExe),
            ffmpegInstalled = File.Exists(ProcessRunner.FfmpegExe),
            trackCount = tracks.Count,
            totalMb = Math.Round(tracks.Sum(t => t.SizeMb), 1),
            tracks = enrichedTracks,
            albums
        };
    }

    public string CreateCollectionInternal(string name, string domain, string color, string description, string coverUrl)
    {
        string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        if (!ValidColors.Contains(color)) color = "indigo";
        lock (_storeLock)
        {
            var col = new UserCollection
            {
                Id = "col_" + Guid.NewGuid().ToString("N")[..10],
                Name = name,
                Domain = domain,
                Color = color,
                Description = description,
                CoverUrl = coverUrl,
                CreatedAt = now,
                UpdatedAt = now
            };
            _store.Collections.Add(col);
            SaveStoreLocked();
            return col.Id;
        }
    }

    public void AddItemToCollectionInternal(string colId, CollectionItemRef item)
    {
        lock (_storeLock)
        {
            var col = _store.Collections.FirstOrDefault(c => c.Id.Equals(colId, StringComparison.OrdinalIgnoreCase));
            if (col == null) return;
            if (item.Domain == "music" && item.Source == "local" && Path.IsPathFullyQualified(item.QueryOrPath))
                item.ExperienceKey = CinemaAndSystemService.AvKey("music", item.QueryOrPath);
            if (col.Items.Any(i => i.Matches(item.Domain, item.ItemId, item.ExperienceKey)))
                return;
            item.AddedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            col.Items.Add(item);
            if (string.IsNullOrWhiteSpace(col.CoverUrl) && !string.IsNullOrWhiteSpace(item.CoverUrl))
                col.CoverUrl = item.CoverUrl;
            col.UpdatedAt = item.AddedAt;
            SaveStoreLocked();
        }
    }

    public void InvalidateLibraryCache()
    {
        lock (_libLock) _cachedTracks = null;
    }

    private static string MapAudioMimeType(string ext) => ext.ToLowerInvariant() switch
    {
        ".flac" => "audio/flac",
        ".wav" => "audio/wav",
        ".mp3" => "audio/mpeg",
        ".m4a" => "audio/mp4",
        ".aac" => "audio/aac",
        ".opus" => "audio/ogg",
        ".ogg" => "audio/ogg",
        ".wma" => "audio/x-ms-wma",
        _ => "application/octet-stream"
    };

    public (string? FilePath, string ContentType) ResolveLocalTrackStream(string trackId)
    {
        var t = GetLocalLibrary(false).FirstOrDefault(x => x.Id.Equals(trackId, StringComparison.OrdinalIgnoreCase));
        if (t == null || !File.Exists(t.FilePath)) return (null, "");
        return (t.FilePath, MapAudioMimeType(Path.GetExtension(t.FilePath)));
    }

    public (string? FilePath, string ContentType) ResolveSafeAudioFileStream(string? requestedPath)
    {
        if (string.IsNullOrWhiteSpace(requestedPath)) return (null, "");
        try
        {
            string cleaned = requestedPath.Trim().Trim('"');
            if (cleaned.Length == 0 || cleaned.IndexOf('\0') >= 0) return (null, "");
            if (cleaned.StartsWith(@"\\.\", StringComparison.Ordinal) || cleaned.StartsWith(@"\\?\", StringComparison.Ordinal) || cleaned.StartsWith(@"\\", StringComparison.Ordinal))
                return (null, "");

            string fullPath = Path.GetFullPath(cleaned);
            string ext = Path.GetExtension(fullPath);
            if (string.IsNullOrWhiteSpace(ext) || !AudioExts.Contains(ext)) return (null, "");
            if (!File.Exists(fullPath)) return (null, "");

            string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (!string.IsNullOrWhiteSpace(winDir))
            {
                string winPrefix = Path.GetFullPath(winDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (fullPath.StartsWith(winPrefix, StringComparison.OrdinalIgnoreCase))
                    return (null, "");
            }

            var fi = new FileInfo(fullPath);
            if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) return (null, "");
            for (DirectoryInfo? dir = fi.Directory; dir != null && dir.Parent != null; dir = dir.Parent)
            {
                if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) return (null, "");
            }

            // Guard against disguised PE binaries (.exe/.dll) renamed to an audio extension
            using (var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                if (fs.Length >= 2)
                {
                    int b0 = fs.ReadByte();
                    int b1 = fs.ReadByte();
                    if (b0 == 'M' && b1 == 'Z') return (null, "");
                }
            }

            return (fullPath, MapAudioMimeType(ext));
        }
        catch
        {
            return (null, "");
        }
    }

    public (string? FilePath, string ContentType) ResolveLocalTrackCover(string trackId)
    {
        var t = GetLocalLibrary(false).FirstOrDefault(x => x.Id.Equals(trackId, StringComparison.OrdinalIgnoreCase));
        if (t == null || string.IsNullOrEmpty(t.CoverPath) || !File.Exists(t.CoverPath)) return (null, "");
        string ext = Path.GetExtension(t.CoverPath).ToLowerInvariant();
        return (t.CoverPath, ext == ".png" ? "image/png" : "image/jpeg");
    }

    public object DeleteLocalTrack(string trackId)
    {
        var t = GetLocalLibrary(false).FirstOrDefault(x => x.Id.Equals(trackId, StringComparison.OrdinalIgnoreCase));
        if (t == null || !File.Exists(t.FilePath)) return new { ok = false, message = "Track not found." };
        try
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(
                t.FilePath,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            string meta = Path.ChangeExtension(t.FilePath, ".meta.json");
            if (File.Exists(meta)) try { File.Delete(meta); } catch { }
            lock (_libLock) _cachedTracks = null;
            return new { ok = true, message = $"Moved '{t.Title}' to Recycle Bin." };
        }
        catch (Exception ex) { return new { ok = false, message = ex.Message }; }
    }

    public object DeleteLocalAlbum(string albumName)
    {
        if (string.IsNullOrWhiteSpace(albumName))
            return new { ok = false, message = "Album name is required." };

        var matching = GetLocalLibrary(false)
            .Where(t => t.Album.Equals(albumName.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (matching.Count == 0)
            return new { ok = false, message = $"Album '{albumName}' not found." };

        try
        {
            var allowedRoots = new List<string> { Path.GetFullPath(LibraryRootDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar };
            foreach (var ed in GetExtraLibraryDirs())
            {
                if (!string.IsNullOrWhiteSpace(ed))
                    allowedRoots.Add(Path.GetFullPath(ed).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar);
            }
            var dirs = matching
                .Select(t => Path.GetDirectoryName(t.FilePath))
                .Where(d => !string.IsNullOrWhiteSpace(d))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            // If every track sits inside one dedicated subfolder under LibraryRootDir or an extra library dir, recycle the entire folder!
            if (dirs.Count == 1 && !string.IsNullOrWhiteSpace(dirs[0]))
            {
                string fullDir = Path.GetFullPath(dirs[0]!).TrimEnd(Path.DirectorySeparatorChar);
                if (allowedRoots.Any(r => fullDir.StartsWith(r, StringComparison.OrdinalIgnoreCase)) && Directory.Exists(fullDir))
                {
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(
                        fullDir,
                        Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                        Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    lock (_libLock) _cachedTracks = null;
                    return new { ok = true, message = $"Moved album '{albumName}' ({matching.Count} tracks) to Recycle Bin." };
                }
            }

            // Otherwise safely recycle each matching track file individually (never wipes an arbitrary parent folder!).
            int moved = 0;
            foreach (var t in matching)
            {
                if (!File.Exists(t.FilePath)) continue;
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(
                    t.FilePath,
                    Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                string meta = Path.ChangeExtension(t.FilePath, ".meta.json");
                if (File.Exists(meta)) try { File.Delete(meta); } catch { }
                moved++;
            }
            lock (_libLock) _cachedTracks = null;
            return new { ok = true, message = $"Moved {moved} track(s) from '{albumName}' to Recycle Bin." };
        }
        catch (Exception ex) { return new { ok = false, message = ex.Message }; }
    }

    // ========================= 3. UNIVERSAL ONLINE SEARCH & STREAMING =========================

    private static bool IsPrivateOrLoopbackIp(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] b = ip.GetAddressBytes();
            return b[0] == 10 || b[0] == 127 || b[0] == 0
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254);
        }
        return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast || (ip.GetAddressBytes()[0] & 0xFE) == 0xFC;
    }

    public static async Task<bool> IsSafePublicUrlAsync(string raw)
    {
        if (!Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
        if (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return false;
        if (IPAddress.TryParse(uri.Host, out var ip)) return !IsPrivateOrLoopbackIp(ip);
        try
        {
            var addrs = await Dns.GetHostAddressesAsync(uri.Host);
            return addrs.Length > 0 && addrs.All(a => !IsPrivateOrLoopbackIp(a));
        }
        catch { return false; }
    }

    public async Task<object> SearchUniversalAsync(string query, string mode = "track")
    {
        string q = (query ?? "").Trim();
        if (string.IsNullOrWhiteSpace(q)) return new { ok = true, results = Array.Empty<object>(), source = "Empty" };

        // Direct URL inspection (YouTube, SoundCloud, Bandcamp, playlists, web audio)
        if (q.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || q.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (!await IsSafePublicUrlAsync(q))
                return new { ok = false, message = "Blocked: only public http:// and https:// URLs are allowed.", results = Array.Empty<object>() };
            if (!File.Exists(ProcessRunner.YtDlpExe))
                return new { ok = false, message = "yt-dlp not installed yet — install it in Companion Setup Hub.", results = Array.Empty<object>() };

            var res = await _runner.RunProcessAsync(ProcessRunner.YtDlpExe,
                new[] { "--flat-playlist", "--dump-single-json", "--no-warnings", q }, 25000, logActivity: false);
            if (!res.Ok || string.IsNullOrWhiteSpace(res.StdOut))
                return new { ok = false, message = "Could not inspect URL: " + (res.StdErr.Length > 160 ? res.StdErr[..160] : res.StdErr), results = Array.Empty<object>() };
            try
            {
                var j = JsonNode.Parse(res.StdOut);
                var list = new List<object>();
                bool isPlaylist = j?["_type"]?.GetValue<string>() == "playlist" && j["entries"] is JsonArray;
                string topTitle = j?["title"]?.GetValue<string>() ?? q;
                string topThumb = j?["thumbnail"]?.GetValue<string>() ?? "";
                if (isPlaylist)
                {
                    var entries = j!["entries"]!.AsArray();
                    list.Add(new
                    {
                        id = "url_pl_" + Math.Abs(q.GetHashCode()),
                        title = topTitle,
                        artist = j["uploader"]?.GetValue<string>() ?? "Playlist / Album",
                        album = topTitle,
                        durationSec = 0,
                        coverUrl = topThumb,
                        sourceUrl = q,
                        isAlbum = true,
                        trackCount = entries.Count,
                        source = j["extractor_key"]?.GetValue<string>() ?? "Web Playlist"
                    });
                    foreach (var e in entries.Take(30))
                    {
                        string eu = e?["url"]?.GetValue<string>() ?? "";
                        if (!string.IsNullOrEmpty(eu) && !eu.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                            eu = $"https://www.youtube.com/watch?v={eu}";
                        list.Add(new
                        {
                            id = "url_" + (e?["id"]?.GetValue<string>() ?? Guid.NewGuid().ToString("N")[..8]),
                            title = e?["title"]?.GetValue<string>() ?? "Track",
                            artist = e?["uploader"]?.GetValue<string>() ?? j["uploader"]?.GetValue<string>() ?? "",
                            album = topTitle,
                            durationSec = (int)Math.Round(e?["duration"]?.GetValue<double>() ?? 0),
                            coverUrl = e?["thumbnails"]?[0]?["url"]?.GetValue<string>() ?? topThumb,
                            sourceUrl = eu,
                            isAlbum = false,
                            trackCount = 1,
                            source = j["extractor_key"]?.GetValue<string>() ?? "Web"
                        });
                    }
                }
                else
                {
                    list.Add(new
                    {
                        id = "url_" + (j?["id"]?.GetValue<string>() ?? Math.Abs(q.GetHashCode()).ToString()),
                        title = topTitle,
                        artist = j?["uploader"]?.GetValue<string>() ?? j?["artist"]?.GetValue<string>() ?? "",
                        album = j?["album"]?.GetValue<string>() ?? "Singles",
                        durationSec = (int)Math.Round(j?["duration"]?.GetValue<double>() ?? 0),
                        coverUrl = topThumb,
                        sourceUrl = q,
                        isAlbum = false,
                        trackCount = 1,
                        source = j?["extractor_key"]?.GetValue<string>() ?? "Web"
                    });
                }
                return new { ok = true, source = "Direct URL", results = list };
            }
            catch (Exception ex)
            {
                return new { ok = false, message = ex.Message, results = Array.Empty<object>() };
            }
        }

        // Fast Deezer track/album search (zero API key, zero Qobuz needed!)
        try
        {
            string ep = mode == "album"
                ? $"https://api.deezer.com/search/album?q={Uri.EscapeDataString(q)}&limit=18"
                : $"https://api.deezer.com/search/track?q={Uri.EscapeDataString(q)}&limit=24";
            string raw = await Http.GetStringAsync(ep);
            var data = JsonNode.Parse(raw)?["data"]?.AsArray();
            if (data != null && data.Count > 0)
            {
                var list = new List<object>();
                foreach (var it in data)
                {
                    if (mode == "album")
                    {
                        string title = it?["title"]?.GetValue<string>() ?? "";
                        string artist = it?["artist"]?["name"]?.GetValue<string>() ?? "";
                        list.Add(new
                        {
                            id = $"dz_alb_{it?["id"]?.ToString()}",
                            albumId = it?["id"]?.ToString() ?? "",
                            title,
                            artist,
                            album = title,
                            durationSec = 0,
                            coverUrl = it?["cover_big"]?.GetValue<string>() ?? it?["cover_medium"]?.GetValue<string>() ?? "",
                            sourceUrl = $"ytsearch1:{artist} {title} full album",
                            isAlbum = true,
                            trackCount = it?["nb_tracks"]?.GetValue<int>() ?? 0,
                            source = "Deezer Catalog"
                        });
                    }
                    else
                    {
                        string title = it?["title"]?.GetValue<string>() ?? "";
                        string artist = it?["artist"]?["name"]?.GetValue<string>() ?? "";
                        string album = it?["album"]?["title"]?.GetValue<string>() ?? "Singles";
                        list.Add(new
                        {
                            id = $"dz_trk_{it?["id"]?.ToString()}",
                            title,
                            artist,
                            album,
                            durationSec = it?["duration"]?.GetValue<int>() ?? 0,
                            coverUrl = it?["album"]?["cover_big"]?.GetValue<string>() ?? it?["album"]?["cover_medium"]?.GetValue<string>() ?? "",
                            previewUrl = it?["preview"]?.GetValue<string>() ?? "",
                            sourceUrl = $"{artist} - {title}",
                            isAlbum = false,
                            trackCount = 1,
                            source = "Internet / Web"
                        });
                    }
                }
                return new { ok = true, source = "Deezer + Web Resolver", results = list };
            }
        }
        catch { }

        // Fast Fallback 2 (<250 ms, zero API key): Apple iTunes Catalog Search when Deezer is rate-limited or unreachable!
        try
        {
            string entity = mode == "album" ? "album" : "song";
            string itRaw = await Http.GetStringAsync($"https://itunes.apple.com/search?term={Uri.EscapeDataString(q)}&media=music&entity={entity}&limit=20");
            var itData = JsonNode.Parse(itRaw)?["results"]?.AsArray();
            if (itData != null && itData.Count > 0)
            {
                var list = new List<object>();
                foreach (var it in itData)
                {
                    string art100 = it?["artworkUrl100"]?.GetValue<string>() ?? "";
                    string hiCover = !string.IsNullOrEmpty(art100) ? art100.Replace("100x100bb", "500x500bb", StringComparison.OrdinalIgnoreCase) : "";
                    string artist = it?["artistName"]?.GetValue<string>() ?? "";
                    if (mode == "album")
                    {
                        string colName = it?["collectionName"]?.GetValue<string>() ?? "";
                        string colId = it?["collectionId"]?.ToString() ?? "";
                        list.Add(new
                        {
                            id = $"it_alb_{colId}",
                            albumId = $"it_{colId}",
                            title = colName,
                            artist,
                            album = colName,
                            durationSec = 0,
                            coverUrl = hiCover,
                            sourceUrl = $"ytsearch1:{artist} {colName} full album",
                            isAlbum = true,
                            trackCount = it?["trackCount"]?.GetValue<int>() ?? 0,
                            source = "iTunes Catalog Fallback"
                        });
                    }
                    else
                    {
                        string title = it?["trackName"]?.GetValue<string>() ?? "";
                        string album = it?["collectionName"]?.GetValue<string>() ?? "Singles";
                        int durMs = it?["trackTimeMillis"]?.GetValue<int>() ?? 0;
                        list.Add(new
                        {
                            id = $"it_trk_{it?["trackId"]?.ToString()}",
                            title,
                            artist,
                            album,
                            durationSec = durMs > 0 ? durMs / 1000 : 0,
                            coverUrl = hiCover,
                            previewUrl = it?["previewUrl"]?.GetValue<string>() ?? "",
                            sourceUrl = $"{artist} - {title}",
                            isAlbum = false,
                            trackCount = 1,
                            source = "iTunes + Web Resolver"
                        });
                    }
                }
                return new { ok = true, source = "iTunes Catalog Fallback", results = list };
            }
        }
        catch { }

        // Fallback 3: yt-dlp ytsearch12
        if (File.Exists(ProcessRunner.YtDlpExe))
        {
            var res = await _runner.RunProcessAsync(ProcessRunner.YtDlpExe,
                new[] { "--flat-playlist", "--dump-single-json", "--no-warnings", $"ytsearch12:{q}" }, 20000, logActivity: false);
            if (res.Ok && !string.IsNullOrWhiteSpace(res.StdOut))
            {
                try
                {
                    var entries = JsonNode.Parse(res.StdOut)?["entries"]?.AsArray();
                    if (entries != null)
                    {
                        var list = entries.Select(e =>
                        {
                            string vid = e?["id"]?.GetValue<string>() ?? "";
                            string title = e?["title"]?.GetValue<string>() ?? "Track";
                            string uploader = e?["uploader"]?.GetValue<string>() ?? "";
                            return (object)new
                            {
                                id = $"yt_{vid}",
                                title,
                                artist = uploader,
                                album = "Singles",
                                durationSec = (int)Math.Round(e?["duration"]?.GetValue<double>() ?? 0),
                                coverUrl = !string.IsNullOrEmpty(vid) ? $"https://i.ytimg.com/vi/{vid}/hqdefault.jpg" : "",
                                sourceUrl = !string.IsNullOrEmpty(vid) ? $"https://www.youtube.com/watch?v={vid}" : title,
                                isAlbum = false,
                                trackCount = 1,
                                source = "YouTube / Web"
                            };
                        }).ToList();
                        return new { ok = true, source = "YouTube / Web", results = list };
                    }
                }
                catch { }
            }
        }

        return new { ok = false, message = "No results found — check internet or paste a direct URL.", results = Array.Empty<object>() };
    }

    public async Task<string?> ResolveOnlineAudioStreamUrlAsync(string queryOrUrl)
    {
        string q = (queryOrUrl ?? "").Trim();
        if (string.IsNullOrWhiteSpace(q)) return null;
        if (_onlineUrlCache.TryGetValue(q, out var cached) && cached.ExpiresUtc > DateTime.UtcNow)
            return cached.Url;

        if (!File.Exists(ProcessRunner.YtDlpExe)) return null;
        string target = (q.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || q.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            ? (await IsSafePublicUrlAsync(q) ? q : "")
            : $"ytsearch1:{q}";
        if (string.IsNullOrEmpty(target)) return null;

        var res = await _runner.RunProcessAsync(ProcessRunner.YtDlpExe,
            new[] { "-f", "bestaudio[ext=m4a]/bestaudio/best", "--no-playlist", "--no-warnings", "-g", target },
            20000, logActivity: false);
        string url = res.StdOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return null;

        _onlineUrlCache[q] = (url, DateTime.UtcNow.AddMinutes(20));
        return url;
    }

    // ========================= 4. UNIVERSAL DOWNLOADER (ANY QUALITY, SINGLE OR ALBUM) =========================

    public static object[] GetQualityTiers() => new object[]
    {
        new { id = "wav",     label = "WAV Uncompressed (~1411 kbps)", kbps = 1411, mbPerMin = 10.58, avgSongMb = 39.7, losslessContainer = true,  note = "Largest size, uncompressed PCM container" },
        new { id = "flac",    label = "FLAC Lossless (~900 kbps)",     kbps = 900,  mbPerMin = 6.75,  avgSongMb = 25.3, losslessContainer = true,  note = "Lossless container (lossy web streams gain no detail)" },
        new { id = "mp3_320", label = "MP3 320 kbps",                  kbps = 320,  mbPerMin = 2.40,  avgSongMb = 9.0,  losslessContainer = false, note = "Universal max-compat high quality" },
        new { id = "m4a_256", label = "M4A / AAC 256 kbps",            kbps = 256,  mbPerMin = 1.92,  avgSongMb = 7.2,  losslessContainer = false, note = "Clean modern AAC, smaller than MP3 320" },
        new { id = "mp3_192", label = "MP3 192 kbps",                  kbps = 192,  mbPerMin = 1.44,  avgSongMb = 5.4,  losslessContainer = false, note = "Balanced size vs quality" },
        new { id = "opus_160",label = "Opus 160 kbps",                 kbps = 160,  mbPerMin = 1.20,  avgSongMb = 4.5,  losslessContainer = false, note = "Best efficiency per MB (matches ~MP3 256)" },
        new { id = "mp3_128", label = "MP3 128 kbps (Compact)",        kbps = 128,  mbPerMin = 0.96,  avgSongMb = 3.6,  losslessContainer = false, note = "Small universal files for large libraries" },
        new { id = "opus_96", label = "Opus 96 kbps (Tiny Archive)",   kbps = 96,   mbPerMin = 0.72,  avgSongMb = 2.7,  losslessContainer = false, note = "Smallest readable audio (~400 songs / GB)" }
    };

    public static double EstimateSizeMb(IEnumerable<int> durationsSec, string? qualityKey)
    {
        double kbps = (qualityKey ?? "flac").ToLowerInvariant() switch
        {
            "wav" => 1411,
            "flac" => 900,
            "mp3_320" => 320,
            "m4a_256" => 256,
            "mp3_192" => 192,
            "opus_160" => 160,
            "mp3_128" => 128,
            "opus_96" => 96,
            _ => 900
        };
        double totalSec = 0;
        foreach (var d in durationsSec) totalSec += d > 0 ? d : 225; // fallback 3:45 average
        return Math.Round((totalSec * kbps / 8.0) / 1024.0, 1);
    }

    private static (string Format, string QualityArg, string Label) MapQuality(string? q) => (q ?? "flac").ToLowerInvariant() switch
    {
        "wav" => ("wav", "0", "WAV Uncompressed"),
        "mp3_320" => ("mp3", "320K", "MP3 320 kbps"),
        "mp3_192" => ("mp3", "192K", "MP3 192 kbps"),
        "mp3_128" => ("mp3", "128K", "MP3 128 kbps"),
        "m4a_256" => ("m4a", "256K", "M4A/AAC 256k"),
        "opus_160" => ("opus", "160K", "Opus 160 kbps"),
        "opus_96" => ("opus", "96K", "Opus 96 kbps"),
        _ => ("flac", "0", "FLAC Lossless")
    };

    private static string SanitizeName(string raw)
    {
        string s = raw ?? "";
        foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
        return MultiWhitespaceRx().Replace(s.Trim(), " ");
    }

    private static readonly SemaphoreSlim _ytDlpBootstrapGate = new(1, 1);

    /// <summary>
    /// Zero-UAC portable yt-dlp.exe auto-bootstrap for brand-new Friend PCs:
    /// if yt-dlp.exe isn't installed yet, downloads official yt-dlp.exe directly from GitHub
    /// into &lt;GameToolsDir&gt;\tools\yt-dlp\yt-dlp.exe so Music downloads work on the very first click!
    /// </summary>
    public async Task<(bool Ok, string ExePath, string Note)> EnsurePortableYtDlpAsync(CancellationToken ct = default)
    {
        if (File.Exists(ProcessRunner.YtDlpExe))
            return (true, ProcessRunner.YtDlpExe, "");

        PcProfileManager.RefreshInstalledTools();
        if (File.Exists(ProcessRunner.YtDlpExe))
            return (true, ProcessRunner.YtDlpExe, "");

        await _ytDlpBootstrapGate.WaitAsync(ct);
        try
        {
            if (File.Exists(ProcessRunner.YtDlpExe))
                return (true, ProcessRunner.YtDlpExe, "");

            string destDir = Path.Combine(PcProfileManager.Current.GameToolsDir, "tools", "yt-dlp");
            string destExe = Path.Combine(destDir, "yt-dlp.exe");
            if (File.Exists(destExe) && new FileInfo(destExe).Length > 1_000_000)
            {
                PcProfileManager.Current.YtDlpExe = destExe;
                PcProfileManager.Save(PcProfileManager.Current);
                return (true, destExe, "Linked portable yt-dlp.exe.");
            }

            Directory.CreateDirectory(destDir);
            string tmp = destExe + ".tmp";
            _runner.Log("Music Downloader", "Auto-downloading official portable yt-dlp.exe (zero UAC) for first-time Music setup…");
            using var dlCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            dlCts.CancelAfter(TimeSpan.FromSeconds(45));
            using var resp = await Http.GetAsync("https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe", HttpCompletionOption.ResponseHeadersRead, dlCts.Token);
            if (!resp.IsSuccessStatusCode)
                return (false, "", $"Could not auto-download yt-dlp.exe (HTTP {(int)resp.StatusCode}).");

            await using (var src = await resp.Content.ReadAsStreamAsync(dlCts.Token))
            await using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await src.CopyToAsync(fs, dlCts.Token);
            }
            if (new FileInfo(tmp).Length < 1_000_000)
            {
                try { File.Delete(tmp); } catch { }
                return (false, "", "Downloaded yt-dlp.exe appears incomplete.");
            }
            File.Move(tmp, destExe, overwrite: true);
            PcProfileManager.Current.YtDlpExe = destExe;
            PcProfileManager.Save(PcProfileManager.Current);
            _runner.Log("Music Downloader", $"Portable yt-dlp.exe ready at {destExe}!");
            return (true, destExe, "Auto-installed portable yt-dlp.exe (zero UAC)!");
        }
        catch (Exception ex)
        {
            return (false, "", $"Auto-setup of yt-dlp.exe failed: {ex.Message}");
        }
        finally
        {
            _ytDlpBootstrapGate.Release();
        }
    }

    public async Task<object> StartDownloadAsync(JsonElement body)
    {
        if (!File.Exists(ProcessRunner.YtDlpExe))
        {
            var boot = await EnsurePortableYtDlpAsync();
            if (!boot.Ok)
                return new { ok = false, missingTool = true, message = $"yt-dlp is not installed yet ({boot.Note}) — click 1-Click Install Essential Pack in Setup." };
        }

        string queryOrUrl = body.TryGetProperty("queryOrUrl", out var qEl) ? (qEl.GetString() ?? "").Trim() : "";
        string title = body.TryGetProperty("title", out var tEl) ? (tEl.GetString() ?? "").Trim() : "";
        string artist = body.TryGetProperty("artist", out var aEl) ? (aEl.GetString() ?? "").Trim() : "";
        string album = body.TryGetProperty("album", out var alEl) ? (alEl.GetString() ?? "").Trim() : "Singles";
        string coverUrl = body.TryGetProperty("coverUrl", out var cvEl) ? (cvEl.GetString() ?? "").Trim() : "";
        string qualityKey = body.TryGetProperty("quality", out var quEl) ? (quEl.GetString() ?? "flac") : "flac";
        bool isAlbum = body.TryGetProperty("isAlbum", out var iaEl) && iaEl.ValueKind == JsonValueKind.True;
        string deezerAlbumId = body.TryGetProperty("albumId", out var dzEl) ? (dzEl.GetString() ?? "").Trim() : "";
        string targetCollectionId = body.TryGetProperty("targetCollectionId", out var tcEl) ? (tcEl.GetString() ?? "").Trim() : "";
        string customSaveDir = body.TryGetProperty("saveDir", out var sdEl) ? (sdEl.GetString() ?? "").Trim() : "";

        if (string.IsNullOrWhiteSpace(queryOrUrl) && string.IsNullOrWhiteSpace(deezerAlbumId))
            return new { ok = false, message = "Enter a song, artist, album, or URL to download." };

        bool isDirectUrl = queryOrUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || queryOrUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        if (isDirectUrl && !await IsSafePublicUrlAsync(queryOrUrl))
            return new { ok = false, message = "Blocked: only public http:// and https:// URLs are allowed." };

        var (fmt, qArg, qLabel) = MapQuality(qualityKey);
        string folderName = SanitizeName(string.IsNullOrWhiteSpace(album) ? "Singles" : album);
        if (string.IsNullOrWhiteSpace(folderName)) folderName = "Singles";
        string baseDir = LibraryRootDir;
        if (!string.IsNullOrWhiteSpace(customSaveDir) && Path.IsPathRooted(customSaveDir))
        {
            baseDir = customSaveDir;
            try
            {
                Directory.CreateDirectory(baseDir);
                if (!baseDir.Equals(LibraryRootDir, StringComparison.OrdinalIgnoreCase))
                    AddExtraLibraryDir(baseDir);
            }
            catch { return new { ok = false, message = $"Cannot write to selected folder: {baseDir}" }; }
        }
        string saveDir = Path.Combine(baseDir, folderName);
        Directory.CreateDirectory(saveDir);

        // Deduplicate identical active/queued music jobs so double-clicks or repeated imports never download the same track/album twice!
        var existingActive = _jobs.Values.FirstOrDefault(j =>
            j.State is "queued" or "downloading" or "converting" &&
            ((isAlbum && !string.IsNullOrEmpty(deezerAlbumId) && string.Equals(j.AlbumId, deezerAlbumId, StringComparison.OrdinalIgnoreCase)) ||
             (!string.IsNullOrEmpty(queryOrUrl) &&
              string.Equals(j.QueryOrUrl.Trim(), queryOrUrl, StringComparison.OrdinalIgnoreCase) &&
              string.Equals(j.SaveDir, saveDir, StringComparison.OrdinalIgnoreCase) &&
              string.Equals(j.Quality, qualityKey, StringComparison.OrdinalIgnoreCase))));
        if (existingActive != null)
        {
            if (!string.IsNullOrEmpty(targetCollectionId) && string.IsNullOrEmpty(existingActive.TargetCollectionId))
                existingActive.TargetCollectionId = targetCollectionId;
            return new
            {
                ok = true,
                deduplicated = true,
                id = existingActive.Id,
                job = existingActive,
                message = $"'{existingActive.Title}' is already downloading ({Math.Round(existingActive.Pct)}%)!"
            };
        }

        string jobId = "mdl_" + Guid.NewGuid().ToString("N")[..10];
        var job = new MusicDownloadJob
        {
            Id = jobId,
            Title = string.IsNullOrWhiteSpace(title) ? queryOrUrl : title,
            Artist = artist,
            Album = folderName,
            QueryOrUrl = queryOrUrl,
            Quality = qualityKey,
            QualityLabel = qLabel,
            IsAlbum = isAlbum,
            AlbumId = deezerAlbumId,
            CoverUrl = coverUrl,
            State = "queued",
            SaveDir = saveDir,
            TargetCollectionId = targetCollectionId,
            CurrentTrack = title
        };
        var cts = new CancellationTokenSource();
        _jobs[jobId] = job;
        _ctsMap[jobId] = cts;
        SaveMusicJobsHistory();
        LiveEventBus.Emit(
            category: "download_started",
            title: $"Music Download Started: {job.Title}",
            summary: $"{qLabel} -> {saveDir}",
            severity: "info",
            details: new[] { $"Quality: {qLabel}", $"Folder: {saveDir}" },
            refreshTargets: new[] { "downloads", "music" },
            jumpTarget: new LiveEventJumpTarget { Tab = "tab-downloads", Label = "View Queue" },
            source: "Universal Music");

        int durationSec = body.TryGetProperty("durationSec", out var durEl) && durEl.ValueKind == JsonValueKind.Number ? durEl.GetInt32() : 0;
        _ = Task.Run(async () =>
        {
            bool acquired = false;
            try
            {
                await _dlSemaphore.WaitAsync(cts.Token);
                acquired = true;
                job.State = "downloading";
                // If user picked a Deezer Album -> fetch exact tracklist and download each track into the album folder!
                if (isAlbum && !string.IsNullOrEmpty(deezerAlbumId))
                {
                    await DownloadDeezerAlbumAsync(job, deezerAlbumId, fmt, qArg, qLabel, coverUrl, cts.Token);
                    return;
                }

                bool useDurationGuard = !isDirectUrl && !isAlbum && durationSec > 15 && !queryOrUrl.StartsWith("ytsearch", StringComparison.OrdinalIgnoreCase);
                string fallbackSingleTarget = isDirectUrl ? queryOrUrl : (queryOrUrl.StartsWith("ytsearch", StringComparison.OrdinalIgnoreCase) ? queryOrUrl : $"ytsearch1:{queryOrUrl}");
                string target = useDurationGuard ? $"ytsearch3:{queryOrUrl}" : fallbackSingleTarget;
                string outTmpl = (!isAlbum && !string.IsNullOrWhiteSpace(title))
                    ? Path.Combine(saveDir, SanitizeName(string.IsNullOrWhiteSpace(artist) ? title : $"{artist} - {title}") + ".%(ext)s")
                    : Path.Combine(saveDir, "%(playlist_index,01)02d - %(title).120s.%(ext)s");

                bool hasFfmpeg = File.Exists(ProcessRunner.FfmpegExe);
                List<string> BuildYtArgs(string tgt, bool withDurFilter)
                {
                    var a = new List<string>();
                    if (hasFfmpeg)
                    {
                        a.AddRange(new[]
                        {
                            "-x", "--audio-format", fmt, "--audio-quality", qArg,
                            "--concurrent-fragments", "8", "--buffer-size", "64K", "--socket-timeout", "15", "--no-cache-dir",
                            "--continue",
                            "--embed-metadata", "--embed-thumbnail", "--write-thumbnail", "--convert-thumbnails", "jpg",
                            "--newline", "--no-warnings", "--ignore-errors",
                            "-o", outTmpl,
                            "--ffmpeg-location", Path.GetDirectoryName(ProcessRunner.FfmpegExe)!
                        });
                        if (UseSponsorBlockMusicClean)
                        {
                            a.Add("--sponsorblock-remove");
                            a.Add(SponsorBlockMusicCategories);
                        }
                    }
                    else
                    {
                        a.AddRange(new[]
                        {
                            "-f", "bestaudio[ext=m4a]/bestaudio[ext=webm]/bestaudio",
                            "--concurrent-fragments", "8", "--buffer-size", "64K", "--socket-timeout", "15", "--no-cache-dir",
                            "--continue",
                            "--write-thumbnail",
                            "--newline", "--no-warnings", "--ignore-errors",
                            "-o", outTmpl
                        });
                    }
                    if (!isAlbum && !isDirectUrl) a.Add("--no-playlist");
                    if (withDurFilter)
                    {
                        int minDur = Math.Max(10, durationSec - 75);
                        int maxDur = durationSec + 90;
                        a.Add("--match-filter");
                        a.Add($"duration >= {minDur} & duration <= {maxDur}");
                        a.Add("--max-downloads");
                        a.Add("1");
                    }
                    a.Add(tgt);
                    return a;
                }

                var filesBefore = Directory.EnumerateFiles(saveDir).Where(f => AudioExts.Contains(Path.GetExtension(f))).ToHashSet(StringComparer.OrdinalIgnoreCase);
                await RunYtDlpWithProgressAsync(BuildYtArgs(target, useDurationGuard), job, cts.Token);

                var filesAfter = Directory.EnumerateFiles(saveDir).Where(f => AudioExts.Contains(Path.GetExtension(f))).ToList();
                var added = filesAfter.Where(f => !filesBefore.Contains(f)).ToList();
                if (added.Count == 0 && useDurationGuard && !cts.IsCancellationRequested)
                {
                    await RunYtDlpWithProgressAsync(BuildYtArgs(fallbackSingleTarget, false), job, cts.Token);
                    filesAfter = Directory.EnumerateFiles(saveDir).Where(f => AudioExts.Contains(Path.GetExtension(f))).ToList();
                    added = filesAfter.Where(f => !filesBefore.Contains(f)).ToList();
                }

                foreach (var fp in added)
                {
                    string effTitle = string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(fp) : title;
                    WriteSidecar(fp, effTitle, artist, folderName, qLabel, queryOrUrl, durationSec);
                    string tid = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(fp.ToLowerInvariant())))[..12].ToLowerInvariant();
                    job.AddedTrackIds.Add(tid);
                    QueueBackgroundTrackAnalysis(artist, effTitle, fp);
                }

                lock (_libLock) _cachedTracks = null;
                if (!string.IsNullOrEmpty(targetCollectionId) && job.AddedTrackIds.Count > 0)
                    AddDownloadedTracksToCollection(targetCollectionId, job.AddedTrackIds, coverUrl);

                job.Pct = 100;
                job.CompletedTracks = Math.Max(job.CompletedTracks, added.Count);
                job.TotalTracks = Math.Max(job.TotalTracks, job.CompletedTracks);
                job.State = cts.IsCancellationRequested ? "cancelled" : (added.Count > 0 ? "completed" : "failed");
                if (job.State == "failed" && string.IsNullOrEmpty(job.Error))
                    job.Error = "No audio file produced (check URL or try another search term).";
                job.FinishedUtc = DateTime.UtcNow;
                _runner.Log("Universal Music", $"{job.State}: {job.Title} ({qLabel}, {added.Count} track(s))");
                if (job.State == "completed")
                {
                    LiveEventBus.Emit(
                        category: "download_finished",
                        title: $"Music Downloaded: {job.Title}",
                        summary: $"Saved {added.Count} track(s) in {qLabel} and refreshed Music Library!",
                        severity: "success",
                        details: new[] { $"Format: {qLabel}", $"Tracks Added: {added.Count}", $"Folder: {saveDir}" },
                        refreshTargets: new[] { "downloads", "music", "collections", "quickhub" },
                        jumpTarget: new LiveEventJumpTarget { Tab = "tab-music", Label = "Open Music" },
                        source: "Universal Music",
                        soundSlot: "download_complete");
                }
                else if (job.State == "failed")
                {
                    LiveEventBus.Emit(
                        category: "error_warning",
                        title: $"Music Download Failed: {job.Title}",
                        summary: job.Error,
                        severity: "error",
                        refreshTargets: new[] { "downloads" },
                        jumpTarget: new LiveEventJumpTarget { Tab = "tab-downloads", Label = "Open Queue" },
                        source: "Universal Music");
                }
            }
            catch (OperationCanceledException)
            {
                bool isPause;
                lock (_pauseJobs) isPause = _pauseJobs.Remove(jobId);
                job.Speed = "";
                if (isPause)
                {
                    job.State = "paused";
                }
                else
                {
                    job.State = "cancelled";
                    job.FinishedUtc = DateTime.UtcNow;
                }
            }
            catch (Exception ex)
            {
                job.State = "failed";
                job.Error = ex.Message;
                job.FinishedUtc = DateTime.UtcNow;
            }
            finally
            {
                if (acquired) _dlSemaphore.Release();
                _ctsMap.TryRemove(jobId, out _);
                cts.Dispose();
                SaveMusicJobsHistory();
            }
        });

        return new { ok = true, id = jobId, job, message = $"Started downloading '{job.Title}' in {qLabel}!" };
    }

    private async Task DownloadDeezerAlbumAsync(MusicDownloadJob job, string albumId, string fmt, string qArg, string qLabel, string coverUrl, CancellationToken ct)
    {
        JsonArray? trArr = null;
        string albTitle = job.Album;
        string albArtist = job.Artist;
        string albCover = coverUrl;

        if (albumId.StartsWith("it_", StringComparison.OrdinalIgnoreCase))
        {
            string numId = albumId[3..];
            string itRaw = await Http.GetStringAsync($"https://itunes.apple.com/lookup?id={Uri.EscapeDataString(numId)}&entity=song", ct);
            var itRes = JsonNode.Parse(itRaw)?["results"]?.AsArray();
            if (itRes != null && itRes.Count > 1)
            {
                var col = itRes[0];
                albTitle = col?["collectionName"]?.GetValue<string>() ?? albTitle;
                albArtist = col?["artistName"]?.GetValue<string>() ?? albArtist;
                string art100 = col?["artworkUrl100"]?.GetValue<string>() ?? "";
                if (!string.IsNullOrEmpty(art100)) albCover = art100.Replace("100x100bb", "500x500bb", StringComparison.OrdinalIgnoreCase);
                trArr = new JsonArray();
                foreach (var t in itRes.Skip(1))
                {
                    if (!string.Equals(t?["wrapperType"]?.GetValue<string>(), "track", StringComparison.OrdinalIgnoreCase)) continue;
                    trArr.Add(new JsonObject
                    {
                        ["title"] = t?["trackName"]?.GetValue<string>() ?? "Track",
                        ["duration"] = (t?["trackTimeMillis"]?.GetValue<int>() ?? 0) / 1000,
                        ["artist"] = new JsonObject { ["name"] = t?["artistName"]?.GetValue<string>() ?? albArtist }
                    });
                }
            }
        }
        else
        {
            string raw = await Http.GetStringAsync($"https://api.deezer.com/album/{Uri.EscapeDataString(albumId)}", ct);
            var j = JsonNode.Parse(raw);
            trArr = j?["tracks"]?["data"]?.AsArray();
            albTitle = j?["title"]?.GetValue<string>() ?? job.Album;
            albArtist = j?["artist"]?["name"]?.GetValue<string>() ?? job.Artist;
            albCover = j?["cover_big"]?.GetValue<string>() ?? coverUrl;
        }

        if (trArr == null || trArr.Count == 0)
        {
            job.State = "failed";
            job.Error = "Album tracklist was empty.";
            job.FinishedUtc = DateTime.UtcNow;
            return;
        }

        job.TotalTracks = trArr.Count;

        if (!string.IsNullOrWhiteSpace(albCover))
        {
            try
            {
                var bytes = await Http.GetByteArrayAsync(albCover, ct);
                await File.WriteAllBytesAsync(Path.Combine(job.SaveDir, "cover.jpg"), bytes, ct);
            }
            catch { }
        }

        // Download up to 3 tracks in parallel with 8 concurrent yt-dlp fragments per track (~3-5x faster full albums!)
        using var albumSem = new SemaphoreSlim(3, 3);
        int doneCount = 0;
        var addedLock = new Lock();
        var trackTasks = trArr.Select((tr, zeroIdx) => Task.Run(async () =>
        {
            await albumSem.WaitAsync(ct);
            try
            {
                ct.ThrowIfCancellationRequested();
                int idx = zeroIdx + 1;
                string tTitle = tr?["title"]?.GetValue<string>() ?? $"Track {idx}";
                string tArt = tr?["artist"]?["name"]?.GetValue<string>() ?? albArtist;
                int tDur = tr?["duration"]?.GetValue<int>() ?? 0;
                job.CurrentTrack = $"{Math.Min(trArr.Count, Volatile.Read(ref doneCount) + 1)}/{trArr.Count}: {tTitle}";

                string stem = SanitizeName($"{idx:D2} - {tArt} - {tTitle}");
                string outTmpl = Path.Combine(job.SaveDir, stem + ".%(ext)s");
                var args = new List<string>
                {
                    "-x", "--audio-format", fmt, "--audio-quality", qArg,
                    "--concurrent-fragments", "8", "--buffer-size", "64K", "--socket-timeout", "15", "--no-cache-dir",
                    "--embed-metadata", "--embed-thumbnail", "--no-playlist",
                    "--newline", "--no-warnings",
                    "-o", outTmpl
                };
                if (File.Exists(ProcessRunner.FfmpegExe))
                {
                    args.Add("--ffmpeg-location");
                    args.Add(Path.GetDirectoryName(ProcessRunner.FfmpegExe)!);
                    if (UseSponsorBlockMusicClean)
                    {
                        args.Add("--sponsorblock-remove");
                        args.Add(SponsorBlockMusicCategories);
                    }
                }
                args.Add($"ytsearch1:{tArt} - {tTitle}");

                await RunYtDlpWithProgressAsync(args, job, ct, trackBasePct: (Volatile.Read(ref doneCount) * 100.0) / trArr.Count, trackSpanPct: 100.0 / trArr.Count);
                string? produced = Directory.EnumerateFiles(job.SaveDir, stem + ".*")
                    .FirstOrDefault(f => AudioExts.Contains(Path.GetExtension(f)));
                int finishedNow = Interlocked.Increment(ref doneCount);
                job.CompletedTracks = finishedNow;
                job.Pct = Math.Min(99.5, Math.Round((finishedNow * 100.0) / trArr.Count, 1));
                if (produced != null)
                {
                    WriteSidecar(produced, tTitle, tArt, albTitle, qLabel, $"ytsearch1:{tArt} - {tTitle}", tDur);
                    string tid = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(produced.ToLowerInvariant())))[..12].ToLowerInvariant();
                    lock (addedLock) job.AddedTrackIds.Add(tid);
                    QueueBackgroundTrackAnalysis(tArt, tTitle, produced);
                }
            }
            finally
            {
                albumSem.Release();
            }
        }, ct)).ToList();

        await Task.WhenAll(trackTasks);

        lock (_libLock) _cachedTracks = null;
        if (!string.IsNullOrEmpty(job.TargetCollectionId) && job.AddedTrackIds.Count > 0)
            AddDownloadedTracksToCollection(job.TargetCollectionId, job.AddedTrackIds, albCover);

        job.Pct = 100;
        job.State = job.AddedTrackIds.Count > 0 ? "completed" : "failed";
        job.FinishedUtc = DateTime.UtcNow;
        _runner.Log("Universal Music", $"Album downloaded: {albTitle} ({job.AddedTrackIds.Count}/{trArr.Count} tracks, {qLabel})");
        if (job.State == "completed")
        {
            LiveEventBus.Emit(
                category: "download_finished",
                title: $"Album Downloaded: {albTitle}",
                summary: $"Saved {job.AddedTrackIds.Count}/{trArr.Count} track(s) in {qLabel} and refreshed Music Library!",
                severity: "success",
                details: new[] { $"Artist: {albArtist}", $"Quality: {qLabel}", $"Tracks: {job.AddedTrackIds.Count}/{trArr.Count}" },
                refreshTargets: new[] { "downloads", "music", "collections", "quickhub" },
                jumpTarget: new LiveEventJumpTarget { Tab = "tab-music", Label = "Open Music" },
                source: "Universal Music",
                soundSlot: "download_complete");
        }
        else
        {
            LiveEventBus.Emit(
                category: "error_warning",
                title: $"Album Download Failed: {albTitle}",
                summary: string.IsNullOrWhiteSpace(job.Error) ? "No tracks could be downloaded." : job.Error,
                severity: "error",
                refreshTargets: new[] { "downloads" },
                source: "Universal Music");
        }
    }

    private static string NormalizeCollectionTrackKey(string? raw) =>
        NonTrackKeyCharsRx().Replace((raw ?? "").ToLowerInvariant(), "");

    private void AddDownloadedTracksToCollection(string collectionId, List<string> trackIds, string fallbackCover)
    {
        var lib = GetLocalLibrary(true);
        lock (_storeLock)
        {
            var col = _store.Collections.FirstOrDefault(c => c.Id.Equals(collectionId, StringComparison.OrdinalIgnoreCase));
            if (col == null) return;
            foreach (var tid in trackIds)
            {
                var tr = lib.FirstOrDefault(x => x.Id.Equals(tid, StringComparison.OrdinalIgnoreCase));
                if (tr == null) continue;
                string recordingKey = CinemaAndSystemService.AvKey("music", tr.FilePath);
                if (col.Items.Any(i => i.Matches("music", tid, recordingKey))) continue;

                string trTitleKey = NormalizeCollectionTrackKey(tr.Title);
                var existingPlaceholder = col.Items.FirstOrDefault(i =>
                    i.Domain == "music" &&
                    !string.Equals(i.Source, "local", StringComparison.OrdinalIgnoreCase) &&
                    ((!string.IsNullOrWhiteSpace(tr.SourceUrl) && string.Equals(i.QueryOrPath?.Trim(), tr.SourceUrl.Trim(), StringComparison.OrdinalIgnoreCase)) ||
                     (!string.IsNullOrEmpty(trTitleKey) && NormalizeCollectionTrackKey(i.Title) == trTitleKey)));

                string resolvedSubtitle = string.IsNullOrEmpty(tr.Artist) ? tr.Album : $"{tr.Artist} • {tr.Album}";
                string resolvedCover = !string.IsNullOrEmpty(tr.CoverPath) ? $"/api/music/universal/cover/{tid}" : fallbackCover;
                if (existingPlaceholder != null)
                {
                    existingPlaceholder.ItemId = tid;
                    existingPlaceholder.ExperienceKey = recordingKey;
                    existingPlaceholder.Title = tr.Title;
                    existingPlaceholder.Subtitle = resolvedSubtitle;
                    if (!string.IsNullOrEmpty(resolvedCover)) existingPlaceholder.CoverUrl = resolvedCover;
                    existingPlaceholder.Source = "local";
                    existingPlaceholder.QueryOrPath = tr.FilePath;
                    if (tr.DurationSec > 0) existingPlaceholder.DurationSec = tr.DurationSec;
                    continue;
                }

                col.Items.Add(new CollectionItemRef
                {
                    Domain = "music",
                    ItemId = tid,
                    ExperienceKey = recordingKey,
                    Title = tr.Title,
                    Subtitle = resolvedSubtitle,
                    CoverUrl = resolvedCover,
                    Source = "local",
                    QueryOrPath = tr.FilePath,
                    DurationSec = tr.DurationSec,
                    AddedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                });
            }
            if (string.IsNullOrWhiteSpace(col.CoverUrl) && !string.IsNullOrWhiteSpace(fallbackCover))
                col.CoverUrl = fallbackCover;
            col.UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            SaveStoreLocked();
        }
    }

    public object CancelAllActiveJobs()
    {
        int cancelled = 0;
        foreach (var j in _jobs.Values.ToList())
        {
            if (j.State is "queued" or "downloading" or "converting" or "paused")
            {
                CancelJob(j.Id);
                cancelled++;
            }
        }
        return new { ok = true, cancelled, message = cancelled > 0 ? $"Cancelled {cancelled} music download(s)." : "No active music downloads to cancel." };
    }

    private static void WriteSidecar(string audioPath, string title, string artist, string album, string quality, string sourceUrl, int durationSec = 0)
    {
        try
        {
            string metaPath = Path.ChangeExtension(audioPath, ".meta.json");
            var obj = new
            {
                title,
                artist,
                album,
                quality,
                sourceUrl,
                durationSec,
                downloadedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
            };
            File.WriteAllText(metaPath, JsonSerializer.Serialize(obj), new UTF8Encoding(false));
        }
        catch { }
    }

    private const string SponsorBlockMusicCategories = "sponsor,intro,outro,selfpromo,music_offtopic";

    public bool UseSponsorBlockMusicClean
    {
        get
        {
            lock (_storeLock) return _store.UseSponsorBlockMusicClean ?? true;
        }
    }

    public object SetUseSponsorBlockMusicClean(bool? enabled = null)
    {
        bool next;
        lock (_storeLock)
        {
            next = enabled ?? !(_store.UseSponsorBlockMusicClean ?? true);
            _store.UseSponsorBlockMusicClean = next;
            SaveStoreLocked();
        }
        return new
        {
            ok = true,
            useSponsorBlockMusicClean = next,
            categories = SponsorBlockMusicCategories,
            message = next
                ? "SponsorBlock Clean Music Mode ENABLED (auto-strips sponsor, intro, outro, self-promo & non-music segments, with automatic offline fallback)."
                : "SponsorBlock Clean Music Mode DISABLED (keeps full unedited audio stream)."
        };
    }

    private static List<string> StripSponsorBlockRemoveArgs(IReadOnlyList<string> args)
    {
        var cleaned = new List<string>(args.Count);
        for (int i = 0; i < args.Count; i++)
        {
            string a = args[i];
            if (a.Equals("--sponsorblock-remove", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < args.Count && !args[i + 1].StartsWith("-", StringComparison.Ordinal))
                    i++;
                continue;
            }
            if (a.StartsWith("--sponsorblock-remove=", StringComparison.OrdinalIgnoreCase))
                continue;
            cleaned.Add(a);
        }
        return cleaned;
    }

    private async Task RunYtDlpWithProgressAsync(
        List<string> args,
        MusicDownloadJob job,
        CancellationToken ct,
        double trackBasePct = 0,
        double trackSpanPct = 100,
        bool allowSponsorBlockFallback = true)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ProcessRunner.YtDlpExe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var proc = Process.Start(psi);
        if (proc == null) throw new InvalidOperationException("Failed to start yt-dlp.");

        using var reg = ct.Register(() =>
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
        });

        var errBuf = new StringBuilder();
        var errTask = Task.Run(async () =>
        {
            while (await proc.StandardError.ReadLineAsync() is { } line)
            {
                if (errBuf.Length < 2400) errBuf.AppendLine(line);
            }
        });

        while (await proc.StandardOutput.ReadLineAsync() is { } line)
        {
            if (line.Contains("SponsorBlock", StringComparison.OrdinalIgnoreCase) && errBuf.Length < 2400)
                errBuf.AppendLine(line);

            var pm = PlaylistIdxRegex().Match(line);
            if (pm.Success && int.TryParse(pm.Groups[1].Value, out int ci) && int.TryParse(pm.Groups[2].Value, out int tot))
            {
                job.CompletedTracks = Math.Max(0, ci - 1);
                job.TotalTracks = Math.Max(1, tot);
            }
            var m = PctRegex().Match(line);
            if (m.Success && double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double p))
            {
                job.Pct = Math.Min(99.5, Math.Round(trackBasePct + (p / 100.0) * trackSpanPct, 1));
            }
            var sm = SpeedRegex().Match(line);
            if (sm.Success) job.Speed = sm.Groups[1].Value;
            if (line.Contains("[ExtractAudio]", StringComparison.OrdinalIgnoreCase) || line.Contains("[SplitChapters]", StringComparison.OrdinalIgnoreCase))
                job.State = "converting";
            var dm = DestRegex().Match(line);
            if (dm.Success) job.CurrentTrack = Path.GetFileName(dm.Groups[1].Value.Trim());
            var am = AlreadyRegex().Match(line);
            if (am.Success) job.CurrentTrack = Path.GetFileName(am.Groups[1].Value.Trim());
        }

        await errTask;
        await proc.WaitForExitAsync(ct);

        string fullErr = errBuf.ToString();
        bool hasSponsorBlockArg = args.Any(a => a.StartsWith("--sponsorblock-remove", StringComparison.OrdinalIgnoreCase));
        if (!ct.IsCancellationRequested
            && allowSponsorBlockFallback
            && hasSponsorBlockArg
            && YtDlpSponsorBlockHttpErrorRx().IsMatch(fullErr)
            && (proc.ExitCode != 0 || fullErr.Contains("ERROR:", StringComparison.OrdinalIgnoreCase)))
        {
            var retryArgs = StripSponsorBlockRemoveArgs(args);
            _runner.Log("SponsorBlock Fallback", "SponsorBlock API returned an HTTP/network error — retrying track download cleanly without --sponsorblock-remove.");
            job.Error = "";
            await RunYtDlpWithProgressAsync(retryArgs, job, ct, trackBasePct, trackSpanPct, allowSponsorBlockFallback: false);
            return;
        }

        if (proc.ExitCode != 0 && !ct.IsCancellationRequested && errBuf.Length > 0)
        {
            // Self-heal once per session if YouTube rotated player JS ciphers (HTTP 403 / Signature extraction failed)
            if (YtDlpCipherRotateRx().IsMatch(fullErr)
                && Interlocked.CompareExchange(ref _ytDlpSelfHealedThisSession, 1, 0) == 0)
            {
                try
                {
                    _runner.Log("yt-dlp Self-Heal", "Detected YouTube extractor cipher update — running 'yt-dlp.exe -U' automatically and retrying...");
                    await _runner.RunProcessAsync(ProcessRunner.YtDlpExe, new[] { "-U" }, 45000, logActivity: false);
                    job.Error = "";
                    await RunYtDlpWithProgressAsync(args, job, ct, trackBasePct, trackSpanPct, allowSponsorBlockFallback);
                    return;
                }
                catch { }
            }
            job.Error = fullErr.Trim().Split('\n').LastOrDefault()?.Trim() ?? "";
        }
    }

    private static string NormalizeChapterAudioFormat(string? audioFormat)
    {
        string raw = (audioFormat ?? "mp3").Trim().ToLowerInvariant();
        if (raw.StartsWith("mp3", StringComparison.Ordinal)) return "mp3";
        if (raw.StartsWith("m4a", StringComparison.Ordinal)) return "m4a";
        if (raw.StartsWith("opus", StringComparison.Ordinal)) return "opus";
        return raw is "flac" or "wav" or "ogg" or "aac" ? raw : "mp3";
    }

    /// <summary>
    /// Tool #3: Downloads a long mix / concert / soundtrack URL and splits embedded chapters into individual tagged audio tracks
    /// inside the user's Music Library folder with live progress tracking.
    /// </summary>
    public async Task<object> DownloadAndSplitChaptersAsync(string url, string? audioFormat = "mp3")
    {
        string cleanUrl = (url ?? "").Trim();
        if (string.IsNullOrWhiteSpace(cleanUrl) ||
            (!cleanUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !cleanUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
        {
            return new { ok = false, message = "Provide a valid public http:// or https:// URL to download and split chapters." };
        }
        if (!await IsSafePublicUrlAsync(cleanUrl))
            return new { ok = false, message = "Blocked: only public http:// and https:// URLs are allowed." };

        if (!File.Exists(ProcessRunner.YtDlpExe))
        {
            var boot = await EnsurePortableYtDlpAsync();
            if (!boot.Ok)
                return new { ok = false, missingTool = true, message = $"yt-dlp is not installed yet ({boot.Note})." };
        }
        if (!File.Exists(ProcessRunner.FfmpegExe))
            return new { ok = false, missingTool = true, message = "FFmpeg is required for --split-chapters audio extraction — install FFmpeg in Companion Setup Hub." };

        string fmt = NormalizeChapterAudioFormat(audioFormat);
        string qLabel = $"{fmt.ToUpperInvariant()} Chapter Split";
        string jobId = "mdl_ch_" + Guid.NewGuid().ToString("N")[..8];
        var job = new MusicDownloadJob
        {
            Id = jobId,
            Title = $"Chapter Split: {cleanUrl}",
            Album = "Chapter Splits",
            QueryOrUrl = cleanUrl,
            Quality = fmt,
            QualityLabel = qLabel,
            IsAlbum = true,
            State = "queued",
            SaveDir = LibraryRootDir,
            CurrentTrack = "Inspecting chapters..."
        };

        var cts = new CancellationTokenSource();
        _jobs[jobId] = job;
        _ctsMap[jobId] = cts;
        SaveMusicJobsHistory();

        string stageRoot = Path.Combine(Path.GetTempPath(), "ucc_chapters_" + jobId);
        string stageChaptersDir = Path.Combine(stageRoot, "chapters");
        string stageFullDir = Path.Combine(stageRoot, "full");
        Directory.CreateDirectory(stageChaptersDir);
        Directory.CreateDirectory(stageFullDir);

        bool acquired = false;
        try
        {
            await _dlSemaphore.WaitAsync(cts.Token);
            acquired = true;
            job.State = "downloading";

            // Quick metadata probe to discover clean album/video title and chapter count
            string videoTitle = "";
            string uploader = "";
            try
            {
                var metaRes = await _runner.RunProcessAsync(
                    ProcessRunner.YtDlpExe,
                    new[] { "--no-playlist", "--dump-single-json", "--no-warnings", cleanUrl },
                    20000,
                    logActivity: false);
                if (metaRes.Ok && !string.IsNullOrWhiteSpace(metaRes.StdOut))
                {
                    var j = JsonNode.Parse(metaRes.StdOut);
                    videoTitle = (j?["title"]?.GetValue<string>() ?? "").Trim();
                    uploader = (j?["uploader"]?.GetValue<string>() ?? j?["artist"]?.GetValue<string>() ?? "").Trim();
                    if (j?["chapters"] is JsonArray chArr && chArr.Count > 0)
                        job.TotalTracks = chArr.Count;
                }
            }
            catch { }

            string albumFolder = SanitizeName(string.IsNullOrWhiteSpace(videoTitle) ? $"Chapters-{DateTime.Now:yyyyMMdd-HHmmss}" : videoTitle);
            if (albumFolder.Length > 85) albumFolder = albumFolder[..85].Trim();
            if (string.IsNullOrWhiteSpace(albumFolder)) albumFolder = "Chapter Splits";

            string destAlbumDir = Path.Combine(LibraryRootDir, albumFolder);
            Directory.CreateDirectory(destAlbumDir);
            job.Title = string.IsNullOrWhiteSpace(videoTitle) ? job.Title : videoTitle;
            job.Artist = uploader;
            job.Album = albumFolder;
            job.SaveDir = destAlbumDir;

            string fullOutTmpl = Path.Combine(stageFullDir, "%(title).80s.%(ext)s");
            string chapterOutTmpl = "chapter:" + Path.Combine(stageChaptersDir, "%(section_number)02d - %(section_title).100s.%(ext)s");

            var args = new List<string>
            {
                "--split-chapters",
                "--embed-metadata",
                "--embed-thumbnail",
                "--write-thumbnail",
                "--convert-thumbnails", "jpg",
                "-x",
                "--audio-format", fmt,
                "--audio-quality", "0",
                "--no-playlist",
                "--concurrent-fragments", "8",
                "--newline",
                "--no-warnings",
                "--ffmpeg-location", Path.GetDirectoryName(ProcessRunner.FfmpegExe)!,
                "-o", fullOutTmpl,
                "-o", chapterOutTmpl,
                cleanUrl
            };

            await RunYtDlpWithProgressAsync(args, job, cts.Token);

            var splitFiles = Directory.EnumerateFiles(stageChaptersDir, "*.*", SearchOption.AllDirectories)
                .Where(f => AudioExts.Contains(Path.GetExtension(f)))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (splitFiles.Count == 0)
            {
                // Video had no chapter markers -> keep the extracted single track cleanly so the user still gets their audio
                splitFiles = Directory.EnumerateFiles(stageFullDir, "*.*", SearchOption.AllDirectories)
                    .Where(f => AudioExts.Contains(Path.GetExtension(f)))
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }

            // Copy cover thumbnail if written
            string? thumbJpg = Directory.EnumerateFiles(stageRoot, "*.jpg", SearchOption.AllDirectories).FirstOrDefault();
            if (!string.IsNullOrEmpty(thumbJpg))
            {
                string coverDst = Path.Combine(destAlbumDir, "cover.jpg");
                if (!File.Exists(coverDst))
                {
                    try { File.Copy(thumbJpg, coverDst, overwrite: false); } catch { }
                }
            }

            var movedTracks = new List<object>();
            foreach (var srcFile in splitFiles)
            {
                string leaf = SanitizeName(Path.GetFileNameWithoutExtension(srcFile)) + Path.GetExtension(srcFile).ToLowerInvariant();
                string dstPath = Path.Combine(destAlbumDir, leaf);
                if (File.Exists(dstPath))
                {
                    string st = Path.GetFileNameWithoutExtension(leaf);
                    string ex = Path.GetExtension(leaf);
                    dstPath = Path.Combine(destAlbumDir, $"{st}-{DateTime.Now:HHmmss}{ex}");
                }
                File.Move(srcFile, dstPath, overwrite: true);

                string trTitle = LeadingTrackNumberRx().Replace(Path.GetFileNameWithoutExtension(dstPath), "").Trim();
                if (string.IsNullOrWhiteSpace(trTitle)) trTitle = Path.GetFileNameWithoutExtension(dstPath);
                WriteSidecar(dstPath, trTitle, uploader, albumFolder, qLabel, cleanUrl);
                string tid = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(dstPath.ToLowerInvariant())))[..12].ToLowerInvariant();
                job.AddedTrackIds.Add(tid);
                QueueBackgroundTrackAnalysis(uploader, trTitle, dstPath);

                movedTracks.Add(new
                {
                    id = tid,
                    title = trTitle,
                    artist = uploader,
                    album = albumFolder,
                    format = fmt.ToUpperInvariant(),
                    filePath = dstPath
                });
            }

            lock (_libLock) _cachedTracks = null;
            job.CompletedTracks = movedTracks.Count;
            job.TotalTracks = Math.Max(1, movedTracks.Count);
            job.Pct = 100;
            job.Speed = "";
            job.State = movedTracks.Count > 0 ? "completed" : "failed";
            if (movedTracks.Count == 0 && string.IsNullOrWhiteSpace(job.Error))
                job.Error = "No chapter audio files were produced from the provided URL.";
            job.FinishedUtc = DateTime.UtcNow;

            if (movedTracks.Count > 0)
            {
                LiveEventBus.Emit(
                    category: "download_finished",
                    title: $"Chapters Split: {job.Title}",
                    summary: $"Extracted {movedTracks.Count} chapter track(s) ({fmt.ToUpperInvariant()}) into {destAlbumDir}",
                    severity: "success",
                    details: new[] { $"Tracks: {movedTracks.Count}", $"Format: {fmt.ToUpperInvariant()}", $"Folder: {destAlbumDir}" },
                    refreshTargets: new[] { "downloads", "music", "quickhub" },
                    jumpTarget: new LiveEventJumpTarget { Tab = "tab-music", Label = "Open Music" },
                    source: "Universal Music",
                    soundSlot: "download_complete");
            }

            return new
            {
                ok = movedTracks.Count > 0,
                id = jobId,
                audioFormat = fmt,
                album = albumFolder,
                saveDir = destAlbumDir,
                trackCount = movedTracks.Count,
                tracks = movedTracks,
                error = job.Error,
                message = movedTracks.Count > 0
                    ? $"Downloaded & split {movedTracks.Count} chapter track(s) ({fmt.ToUpperInvariant()}) into '{albumFolder}'!"
                    : $"Chapter split failed: {job.Error}"
            };
        }
        catch (OperationCanceledException)
        {
            job.State = "cancelled";
            job.Speed = "";
            job.FinishedUtc = DateTime.UtcNow;
            return new { ok = false, id = jobId, cancelled = true, message = "Chapter download & split was cancelled." };
        }
        catch (Exception ex)
        {
            job.State = "failed";
            job.Error = ex.Message;
            job.Speed = "";
            job.FinishedUtc = DateTime.UtcNow;
            return new { ok = false, id = jobId, message = $"Chapter split failed: {ex.Message}" };
        }
        finally
        {
            if (acquired) _dlSemaphore.Release();
            _ctsMap.TryRemove(jobId, out _);
            cts.Dispose();
            SaveMusicJobsHistory();
            try { if (Directory.Exists(stageRoot)) Directory.Delete(stageRoot, recursive: true); } catch { }
        }
    }

    /// <summary>
    /// Tool #3: Runs `yt-dlp.exe -U` self-update and returns the active binary version + update console output.
    /// </summary>
    public async Task<object> SelfUpdateYtDlpAsync()
    {
        if (!File.Exists(ProcessRunner.YtDlpExe))
        {
            var boot = await EnsurePortableYtDlpAsync();
            if (!boot.Ok)
                return new { ok = false, version = "", output = boot.Note, message = $"yt-dlp is not installed ({boot.Note})." };
        }

        string exe = ProcessRunner.YtDlpExe;
        var updRes = await _runner.RunProcessAsync(exe, new[] { "-U" }, 60000, logActivity: true, logTitle: "yt-dlp Self-Update");
        var verRes = await _runner.RunProcessAsync(exe, new[] { "--version" }, 10000, logActivity: false);
        string version = (verRes.StdOut ?? "").Trim().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
        Interlocked.Exchange(ref _ytDlpSelfHealedThisSession, 0);

        string output = updRes.Combined;
        bool ok = updRes.Ok || !string.IsNullOrWhiteSpace(version);
        return new
        {
            ok,
            version,
            exePath = exe,
            exitCode = updRes.ExitCode,
            output,
            message = !string.IsNullOrWhiteSpace(version)
                ? $"yt-dlp is ready on v{version} ({ProcessRunner.SanitizeSingleLine(output, 140)})."
                : ProcessRunner.SanitizeSingleLine(output, 180)
        };
    }

    public object GetDownloadsSnapshot()
    {
        var list = _jobs.Values
            .OrderByDescending(j => j.State is "downloading" or "converting")
            .ThenByDescending(j => j.State == "queued")
            .ThenByDescending(j => j.Priority)
            .ThenByDescending(j => j.StartedUtc)
            .Take(60)
            .ToList();
        return new
        {
            ok = true,
            useSponsorBlockMusicClean = UseSponsorBlockMusicClean,
            activeCount = list.Count(j => j.State is "queued" or "downloading" or "converting"),
            pausedCount = list.Count(j => j.State == "paused"),
            jobs = list
        };
    }

    public object PauseJob(string id)
    {
        if (!_jobs.TryGetValue(id, out var j)) return new { ok = false, message = "Music job not found." };
        if (_ctsMap.TryGetValue(id, out var cts))
        {
            lock (_pauseJobs) _pauseJobs.Add(id);
            j.State = "paused";
            j.Speed = "";
            cts.Cancel();
            SaveMusicJobsHistory();
            return new { ok = true, message = $"Paused '{j.Title}'." };
        }
        if (j.State == "queued")
        {
            j.State = "paused";
            SaveMusicJobsHistory();
            return new { ok = true, message = $"Paused '{j.Title}'." };
        }
        return new { ok = false, message = "Job is not active." };
    }

    public async Task<object> ResumeOrRetryJobAsync(string id)
    {
        if (!_jobs.TryGetValue(id, out var old)) return new { ok = false, message = "Music job not found." };
        if (_ctsMap.ContainsKey(id)) return new { ok = false, message = "Job is already active." };
        string baseSave = !string.IsNullOrWhiteSpace(old.SaveDir) ? (Path.GetDirectoryName(old.SaveDir) ?? LibraryRootDir) : LibraryRootDir;
        var payload = new Dictionary<string, object?>
        {
            ["queryOrUrl"] = old.QueryOrUrl,
            ["title"] = old.Title,
            ["artist"] = old.Artist,
            ["album"] = old.Album,
            ["coverUrl"] = old.CoverUrl,
            ["quality"] = old.Quality,
            ["isAlbum"] = old.IsAlbum,
            ["albumId"] = old.AlbumId,
            ["targetCollectionId"] = old.TargetCollectionId,
            ["saveDir"] = baseSave
        };
        _jobs.TryRemove(id, out _);
        SaveMusicJobsHistory();
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(payload));
        return await StartDownloadAsync(doc.RootElement.Clone());
    }

    public object RemoveJob(string id)
    {
        if (_ctsMap.TryGetValue(id, out var cts)) cts.Cancel();
        bool rem = _jobs.TryRemove(id, out _);
        SaveMusicJobsHistory();
        return new { ok = rem, message = rem ? "Removed music job." : "Job not found." };
    }

    public object MoveJobPriority(string id, string dir)
    {
        if (!_jobs.TryGetValue(id, out var j)) return new { ok = false, message = "Job not found." };
        int maxP = _jobs.Values.Count > 0 ? _jobs.Values.Max(x => x.Priority) : 0;
        j.Priority = dir == "top" ? maxP + 10 : (dir == "up" ? j.Priority + 1 : Math.Max(0, j.Priority - 1));
        SaveMusicJobsHistory();
        return new { ok = true, message = "Updated music queue priority." };
    }

    public object CancelJob(string id)
    {
        if (_ctsMap.TryGetValue(id, out var cts))
        {
            cts.Cancel();
            return new { ok = true, message = "Cancelled music download." };
        }
        if (_jobs.TryGetValue(id, out var j) && j.State is "paused" or "queued")
        {
            j.State = "cancelled";
            j.FinishedUtc = DateTime.UtcNow;
            SaveMusicJobsHistory();
            return new { ok = true, message = "Cancelled music download." };
        }
        return new { ok = false, message = "Job not active." };
    }

    public object ClearFinishedJobs()
    {
        int removed = 0;
        foreach (var kv in _jobs.ToList())
        {
            if (kv.Value.State is "completed" or "failed" or "cancelled")
            {
                if (_jobs.TryRemove(kv.Key, out _)) removed++;
            }
        }
        SaveMusicJobsHistory();
        return new { ok = true, removed };
    }

    public async Task<object> RetryIncompleteAlbumAsync(string albumName, string quality = "flac")
    {
        if (string.IsNullOrWhiteSpace(albumName))
            return new { ok = false, message = "Album name is required." };

        string folder = Path.Combine(LibraryRootDir, albumName.Trim());
        if (!Directory.Exists(folder))
        {
            var match = GetLocalLibrary(false).FirstOrDefault(t => t.Album.Equals(albumName.Trim(), StringComparison.OrdinalIgnoreCase));
            folder = match != null ? (Path.GetDirectoryName(match.FilePath) ?? "") : "";
        }
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            return new { ok = false, message = $"Album folder not found for '{albumName}'." };

        var files = Directory.EnumerateFiles(folder).ToList();
        var audioStems = files
            .Where(f => AudioExts.Contains(Path.GetExtension(f)))
            .Select(f => Path.GetFileNameWithoutExtension(f))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var orphans = files
            .Where(f =>
            {
                string ext = Path.GetExtension(f).ToLowerInvariant();
                string stem = Path.GetFileNameWithoutExtension(f);
                if (ext is ".part" or ".ytdl" or ".temp") return true;
                if (ext is ".webp" or ".webm" && !audioStems.Contains(stem) && !stem.Equals("cover", StringComparison.OrdinalIgnoreCase)) return true;
                return false;
            })
            .ToList();

        if (orphans.Count == 0)
            return new { ok = false, message = $"No incomplete files found in '{albumName}'." };

        int queued = 0;
        var seenStems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var op in orphans)
        {
            string stem = Path.GetFileNameWithoutExtension(op);
            // Strip trailing .part/.ytdl double extension
            stem = TrailingAudioExtRx().Replace(stem, "");
            if (!seenStems.Add(stem)) continue;

            // Clean leading track number "06 - Artist - Title" -> query "Artist - Title"
            string cleanQuery = LeadingTrackNumberRx().Replace(stem, "").Trim();
            string artist = "";
            string title = cleanQuery;
            int sep = cleanQuery.IndexOf(" - ", StringComparison.Ordinal);
            if (sep > 0)
            {
                artist = cleanQuery[..sep].Trim();
                title = cleanQuery[(sep + 3)..].Trim();
            }

            var payload = new Dictionary<string, object?>
            {
                ["queryOrUrl"] = cleanQuery,
                ["title"] = title,
                ["artist"] = artist,
                ["album"] = albumName.Trim(),
                ["quality"] = string.IsNullOrWhiteSpace(quality) ? "flac" : quality,
                ["isAlbum"] = false,
                ["saveDir"] = Path.GetDirectoryName(folder) ?? LibraryRootDir
            };
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(payload));
            var r = await StartDownloadAsync(doc.RootElement.Clone());
            if (JsonSerializer.Serialize(r).Contains("\"ok\":true"))
            {
                queued++;
                try { File.Delete(op); } catch { }
            }
        }

        return new
        {
            ok = queued > 0,
            queued,
            message = queued > 0
                ? $"Removed {queued} incomplete file(s) and queued clean re-download(s) for '{albumName}'!"
                : "Could not queue retry download."
        };
    }

    [GeneratedRegex(@"\[download\]\s+(\d{1,3}(?:\.\d+)?)%")]
    private static partial Regex PctRegex();

    [GeneratedRegex(@"at\s+([^\s]+/s)")]
    private static partial Regex SpeedRegex();

    [GeneratedRegex(@"\[download\]\s+Downloading item\s+(\d+)\s+of\s+(\d+)")]
    private static partial Regex PlaylistIdxRegex();

    [GeneratedRegex(@"\[(?:ExtractAudio|download)\]\s+Destination:\s+(.+)$")]
    private static partial Regex DestRegex();

    [GeneratedRegex(@"\[download\]\s+(.+?)\s+has already been downloaded")]
    private static partial Regex AlreadyRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiWhitespaceRx();

    [GeneratedRegex(@"[^a-z0-9\u00c0-\u024f]+")]
    private static partial Regex NonTrackKeyCharsRx();

    [GeneratedRegex(@"(?i)(Signature extraction failed|Unable to extract|HTTP Error 403|nsig extraction failed)")]
    private static partial Regex YtDlpCipherRotateRx();

    [GeneratedRegex(@"(?i)(\[SponsorBlock\]|sponsorblock\.ajay\.app|SponsorBlock API)")]
    private static partial Regex YtDlpSponsorBlockHttpErrorRx();

    [GeneratedRegex(@"\.(webm|m4a|mp3|flac|wav|opus|ogg)$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingAudioExtRx();

    [GeneratedRegex(@"^\d{1,3}\s*[-.]\s*")]
    private static partial Regex LeadingTrackNumberRx();
}
