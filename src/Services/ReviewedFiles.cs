using System.Security.Cryptography;
using System.Text.Json;

namespace UltimateControlCenter.Services;

/// <summary>A review is tied to both ends of each file operation. An empty hash means absent.</summary>
internal sealed record ReviewedChange(string Relative, string Before, string After, long Bytes, string Source)
{
    public string Action => Before.Length == 0 ? "add" : After.Length == 0 ? "remove" : "replace";
}

internal sealed record FileReview(string Folder, string Context, List<ReviewedChange> Changes, List<string> Kept)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string Stamp => ReviewedFiles.Digest(new { Folder, Context, Changes, Kept });
}

internal static class ReviewedFiles
{
    internal static string Digest(object value) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    internal static string Hash(string path)
    {
        if (Directory.Exists(path)) throw new IOException($"Expected a regular file at {path}.");
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        catch (FileNotFoundException) { return ""; }
        catch (DirectoryNotFoundException) { return ""; }
    }

    private static void Plain(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"Linked path needs manual review: {path}.");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }

    internal static string Below(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative))
            throw new InvalidDataException("A relative file path is required.");
        string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        Plain(path);
        foreach (string part in relative.Split('\\', '/'))
        {
            if (part is ".." or "." or "" || part.EndsWith(' ') || part.EndsWith('.') ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new InvalidDataException($"Unsupported path in update: {relative}.");
            path = Path.Combine(path, part);
            Plain(path);
        }
        return path;
    }

    internal static IEnumerable<string> Walk(string root)
    {
        var todo = new Stack<string>();
        todo.Push(root);
        while (todo.TryPop(out string? dir))
        {
            Plain(dir);
            foreach (var item in Directory.EnumerateFileSystemEntries(dir))
            {
                Plain(item);
                if (Directory.Exists(item)) todo.Push(item);
                else yield return item;
            }
        }
    }

    internal static bool Protected(string rel) =>
        rel.Split('\\', '/').Any(part => part.StartsWith(".ucc-", StringComparison.OrdinalIgnoreCase) ||
            new[] { "Saved", "Profiles", "Save", "SaveData", "Saves", "SaveGames", "SaveGame", "steam_settings",
                "userdata", ".egstore", "PlayerData", "user_data" }.Contains(part, StringComparer.OrdinalIgnoreCase)) ||
        new[] { ".sav", ".save", ".savegame" }.Contains(Path.GetExtension(rel), StringComparer.OrdinalIgnoreCase);

    internal static FileReview Plan(string install, string source, string subfolder, string context,
        Func<string, string, string, bool> preserve)
    {
        string destRoot = subfolder.Length == 0 ? install : Below(install, subfolder);
        var plan = new FileReview(install, context, [], []);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in Walk(source).Order(StringComparer.OrdinalIgnoreCase))
        {
            string rel = Path.GetRelativePath(install, Path.Combine(destRoot, Path.GetRelativePath(source, file)));
            string dest = Below(install, rel);
            if (!names.Add(rel)) throw new IOException($"Two source files address {rel}.");
            if (Protected(rel) || preserve(rel, dest, file))
            {
                plan.Kept.Add(rel);
                continue;
            }
            string before = Hash(dest), after = Hash(file);
            if (after.Length == 0) throw new IOException($"Source disappeared: {rel}.");
            if (before != after)
                plan.Changes.Add(new(rel, before, after, new FileInfo(file).Length, file));
        }
        return plan;
    }

    internal static string[] Conflicts(FileReview plan)
    {
        List<string> result = [];
        foreach (var c in plan.Changes)
        {
            if (Hash(Below(plan.Folder, c.Relative)) != c.Before) result.Add($"{c.Relative} · destination changed");
            if (c.After.Length > 0 && Hash(c.Source) != c.After) result.Add($"{c.Relative} · source changed");
        }
        return result.ToArray();
    }

    private static void ApplyOne(string root, ReviewedChange change)
    {
        string target = Below(root, change.Relative);
        string tmp = target + "." + Guid.NewGuid().ToString("N") + ".ucc-tmp";
        try
        {
            if (change.After.Length > 0)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(change.Source, tmp, false);
                if (Hash(tmp) != change.After) throw new IOException($"Source changed: {change.Relative}.");
            }
            if (Hash(Below(root, change.Relative)) != change.Before)
                throw new IOException($"Preserving a newer change to {change.Relative}.");
            if (change.After.Length == 0) File.Delete(target);
            else File.Move(tmp, target, change.Before.Length > 0);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    internal static void Save(string path, object data)
    {
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, data);
                stream.Flush(true);
            }
            File.Move(tmp, path, true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    internal static FileReview Reverse(FileReview plan, string backup)
    {
        var inverse = new FileReview(plan.Folder, plan.Stamp, [], []);
        foreach (var c in plan.Changes.AsEnumerable().Reverse())
        {
            string from = c.Before.Length == 0 ? "" : Below(backup, "originals/" + c.Relative);
            inverse.Changes.Add(new(c.Relative, c.After, c.Before,
                File.Exists(from) ? new FileInfo(from).Length : 0, from));
        }
        return inverse;
    }

    // Prepare and verify every backup before the first write. Keep an on-disk recovery
    // journal even for interrupted operations and compensate only our own changes.
    internal static void Commit(FileReview plan, string stamp, string backup)
    {
        if (plan.Changes.Count == 0 || plan.Stamp != stamp)
            throw new InvalidOperationException("Review this set of changes again.");
        string[] conflicts = Conflicts(plan);
        if (conflicts.Length > 0) throw new IOException("Review again. " + string.Join(", ", conflicts.Take(5)));
        if (Directory.Exists(backup)) throw new IOException("A backup already exists here.");
        Directory.CreateDirectory(backup);
        foreach (var c in plan.Changes.Where(c => c.Before.Length > 0))
        {
            string saved = Below(backup, "originals/" + c.Relative);
            Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
            File.Copy(Below(plan.Folder, c.Relative), saved, false);
            if (Hash(saved) != c.Before) throw new IOException($"Backup check failed: {c.Relative}.");
        }

        string journal = Below(backup, "changes.json");
        Save(journal, plan);
        var inverse = Reverse(plan, backup);
        int applied = 0;
        try
        {
            foreach (var change in plan.Changes)
            {
                ApplyOne(plan.Folder, change);
                applied++;
                if (Hash(Below(plan.Folder, change.Relative)) != change.After)
                    throw new IOException($"Readback failed for {change.Relative}.");
            }
            Save(Below(backup, "complete.json"), plan.Stamp);
        }
        catch (Exception ex)
        {
            var errors = new List<string>();
            foreach (var undo in inverse.Changes.TakeLast(applied))
            {
                try
                {
                    ApplyOne(plan.Folder, undo);
                    if (Hash(Below(plan.Folder, undo.Relative)) != undo.After) errors.Add(undo.Relative);
                }
                catch (Exception e) { errors.Add($"{undo.Relative} ({e.Message})"); }
            }
            string info = errors.Count == 0 ? "Earlier changes reversed." : $"Manual recovery needed for {string.Join(", ", errors)}.";
            throw new IOException($"{ex.Message} {info} Backup: {backup}", ex);
        }
    }

    internal static string Attempt(string shield, string kind) =>
        Below(shield, kind + "-" + Guid.NewGuid().ToString("N"));

    // Missing journal means backup preparation stopped before the first destination write.
    // A partial write can be undone only for files still matching this exact operation.
    internal static FileReview? Interrupted(string path, string folder, string stamp)
    {
        string raw;
        try { raw = File.ReadAllText(Below(path, "changes.json")); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        var plan = JsonSerializer.Deserialize<FileReview>(raw);
        if (plan == null || plan.Stamp != stamp || !string.Equals(plan.Folder, folder, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("This recovery journal has changed. Check the backup manually.");
        var reverse = Reverse(plan, path);
        reverse.Changes.RemoveAll(c => Hash(Below(folder, c.Relative)) == c.After);
        return reverse.Changes.Count == 0 ? null : reverse;
    }

    internal static FileReview Load(string path, string folder, string stamp)
    {
        var plan = JsonSerializer.Deserialize<FileReview>(File.ReadAllText(Below(path, "changes.json")));
        if (plan == null || plan.Stamp != stamp || !string.Equals(plan.Folder, folder, StringComparison.OrdinalIgnoreCase) ||
            JsonSerializer.Deserialize<string>(File.ReadAllText(Below(path, "complete.json"))) != stamp)
            throw new InvalidDataException("This backup is incomplete or changed. Manual review required.");
        return plan;
    }
}
