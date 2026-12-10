using System.Text.Json;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Scanning;

namespace AssetLibrarian.Core.Organising;

public sealed class JournalEntry
{
    public string Batch { get; set; } = "";
    public string Label { get; set; } = "";
    public DateTime Time { get; set; }
    /// <summary>"move", "extract", "relink" (packs re-pointed from one licence file to another), "delete" (permanent, only after typed confirmation) or "undo".</summary>
    public string Op { get; set; } = "move";
    public string? From { get; set; }
    public string? To { get; set; }
    /// <summary>For "relink": the licence link that moved (its files, label and vendor), so Undo can put it back.</summary>
    public List<string>? Members { get; set; }
    public string? LinkLabel { get; set; }
    public string? LinkVendor { get; set; }
    /// <summary>For "relink": the import records whose licence file was re-pointed.</summary>
    public List<string>? ImportIds { get; set; }
}

public sealed class MoveFailure
{
    public string From = "", To = "", Reason = "";
}

/// <summary>
/// Every change to the library goes through here. Moves never overwrite, every step is written to
/// .assetlibrarian/journal.jsonl before it happens, and a whole batch can be undone.
/// There is deliberately no delete method except <see cref="Quarantine.EmptyPermanently"/>, which needs a typed confirmation.
/// </summary>
public sealed class FileOps
{
    private readonly LibraryPaths _paths;
    public FileOps(LibraryPaths paths) => _paths = paths;

    public string NewBatch() => DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6];

    /// <summary>Moves a file (and its Unity .meta sidecar if there is one). Returns null on success or a reason on failure.</summary>
    public string? Move(string fromRel, string toRel, string batch, string label, Catalogue? catalogue = null)
    {
        var src = _paths.Full(fromRel);
        var dst = _paths.Full(toRel);
        if (!File.Exists(src)) return "source file is missing";
        if (File.Exists(dst)) return "a file already exists at the destination";
        if (!PathSafety.IsInside(dst, _paths.Root)) return "destination is outside the library";

        Append(new JournalEntry { Batch = batch, Label = label, Time = DateTime.Now, Op = "move", From = fromRel, To = toRel });
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dst)!);
        long size = new FileInfo(src).Length;
        File.Move(src, dst, overwrite: false);
        if (new FileInfo(dst).Length != size) return "size changed during move, check this file";

        var meta = src + ".meta";
        if (File.Exists(meta) && !File.Exists(dst + ".meta"))
        {
            Append(new JournalEntry { Batch = batch, Label = label, Time = DateTime.Now, Op = "move", From = fromRel + ".meta", To = toRel + ".meta" });
            File.Move(meta, dst + ".meta", overwrite: false);
        }
        catalogue?.RenamePath(fromRel, toRel);
        return null;
    }

    public void Log(JournalEntry e) => Append(e);

    /// <summary>Removes folders left empty after moves. Only folders with nothing at all in them are touched.</summary>
    public int RemoveEmptyFolders(IEnumerable<string> startingDirsRel)
    {
        int removed = 0;
        foreach (var rel in startingDirsRel.Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(d => d.Length))
        {
            var dir = _paths.Full(rel);
            while (Directory.Exists(dir) && !SamePath(dir, _paths.Root) && !Directory.EnumerateFileSystemEntries(dir).Any())
            {
                Directory.Delete(dir, recursive: false); // throws if anything is inside, by design
                removed++;
                dir = System.IO.Path.GetDirectoryName(dir)!;
            }
        }
        return removed;
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(System.IO.Path.GetFullPath(a).TrimEnd('\\', '/'), System.IO.Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    public List<JournalEntry> ReadJournal()
    {
        if (!File.Exists(_paths.JournalFile)) return new();
        return File.ReadLines(_paths.JournalFile)
            .Where(l => l.Length > 0)
            .Select(l => JsonSerializer.Deserialize<JournalEntry>(l, Json.Options)!)
            .ToList();
    }

    /// <summary>Batches that can still be undone, newest first.</summary>
    public List<(string Batch, string Label, DateTime Time, int Moves)> UndoableBatches()
    {
        var all = ReadJournal();
        var undone = all.Where(e => e.Op is "undo" or "purge").Select(e => e.Batch).ToHashSet();
        return all.Where(e => e.Op == "move" && !undone.Contains(e.Batch))
            .GroupBy(e => e.Batch)
            .Select(g => (g.Key, g.First().Label, g.First().Time, g.Count()))
            .OrderByDescending(b => b.Item3)
            .ToList();
    }

    /// <summary>Moves every file in the batch back where it was. Files that have since moved again are reported, not forced.</summary>
    public List<MoveFailure> Undo(string batch, Catalogue? catalogue = null)
    {
        var failures = new List<MoveFailure>();
        var moves = ReadJournal().Where(e => e.Batch == batch && e.Op == "move").Reverse().ToList();
        var undoBatch = NewBatch();
        var restored = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in moves)
        {
            var dst = _paths.Full(m.To!);
            var src = _paths.Full(m.From!);
            if (!File.Exists(dst)) { failures.Add(new() { From = m.To!, To = m.From!, Reason = "file is no longer where it was moved to" }); continue; }
            if (File.Exists(src)) { failures.Add(new() { From = m.To!, To = m.From!, Reason = "something else now exists at the original path" }); continue; }
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(src)!);
            File.Move(dst, src, overwrite: false);
            restored.Add(m.From!);
            if (!m.To!.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) catalogue?.RenamePath(m.To!, m.From!);
        }
        // Licence clean-up: packs that were pointed at the kept copy point at their own copy again, once it's back.
        if (catalogue != null)
        {
            var relinks = ReadJournal().Where(e => e.Batch == batch && e.Op == "relink").Reverse().ToList();
            // Only for copies this undo actually moved back: a different file now at that path must never get the links.
            foreach (var r in relinks.Where(r => r.From != null && restored.Contains(r.From)))
                LicenceDedupe.Revert(catalogue, r);
            if (relinks.Count > 0) Scanner.ApplyLicenceLinks(catalogue);
        }
        // Only mark the batch as undone when everything went back, so a partly failed undo can be retried
        // after the conflict is cleared (moves that already went back are simply reported again).
        if (failures.Count == 0)
            Append(new JournalEntry { Batch = batch, Label = "undo " + undoBatch, Time = DateTime.Now, Op = "undo" });
        RemoveEmptyFolders(moves.Select(m => System.IO.Path.GetDirectoryName(m.To!.Replace('/', System.IO.Path.DirectorySeparatorChar))!.Replace('\\', '/')).Where(d => d.Length > 0));
        return failures;
    }

    private void Append(JournalEntry e)
    {
        _paths.EnsureAppDir();
        File.AppendAllText(_paths.JournalFile, JsonSerializer.Serialize(e, Json.Options) + Environment.NewLine);
    }
}

public static class CatalogueExtensions
{
    /// <summary>Updates records after a file moves, so a rescan isn't needed (and .unitypackage contents aren't re-read).</summary>
    public static void RenamePath(this Catalogue cat, string fromRel, string toRel)
    {
        // Moved back out of the library (undoing "Import downloads"): it's no longer part of the catalogue.
        if (System.IO.Path.IsPathRooted(toRel))
        {
            cat.Assets.RemoveAll(a => a.Path.Equals(fromRel, StringComparison.OrdinalIgnoreCase));
            return;
        }
        // Groups and import records point at files by path: follow the move.
        string Re(string id) => id.Equals(fromRel, StringComparison.OrdinalIgnoreCase) ? toRel
            : id.StartsWith(fromRel + "::", StringComparison.OrdinalIgnoreCase) ? toRel + id[fromRel.Length..] : id;
        foreach (var g in cat.Groups)
        {
            g.MainId = Re(g.MainId);
            for (int i = 0; i < g.RelatedIds.Count; i++) g.RelatedIds[i] = Re(g.RelatedIds[i]);
            if (g.Variants != null) foreach (var v in g.Variants) for (int i = 0; i < v.TextureIds.Count; i++) v.TextureIds[i] = Re(v.TextureIds[i]);
        }
        foreach (var p in cat.Imported)
        {
            for (int i = 0; i < p.Files.Count; i++) p.Files[i] = Re(p.Files[i]);
            if (p.KeptArchive != null) p.KeptArchive = Re(p.KeptArchive);
            if (p.Cover != null) p.Cover = Re(p.Cover);
            if (p.LicenceFile != null) p.LicenceFile = Re(p.LicenceFile);
        }
        foreach (var l in cat.LicenceLinks)
        {
            l.File = Re(l.File);
            for (int i = 0; i < l.Members.Count; i++) l.Members[i] = Re(l.Members[i]);
        }
        foreach (var a in cat.Assets.Where(a => a.Path.Equals(fromRel, StringComparison.OrdinalIgnoreCase)))
        {
            a.Path = toRel;
            a.Id = AssetRecord.MakeId(toRel, a.InnerPath);
            if (a.InnerPath == null) a.Name = System.IO.Path.GetFileName(toRel);
        }
    }

    /// <summary>Recomputes pack keys from paths and carries pack details (name, vendor, licence) over to the new keys.</summary>
    public static void RekeyPacks(this Catalogue cat)
    {
        var oldPacks = cat.PackIndex();
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var before = cat.Assets.Select(a => a.PackKey).ToList();
        // Every entry inside a package shares the package's path: work each path's key out once.
        var keyOfPath = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var a in cat.Assets)
        {
            if (!keyOfPath.TryGetValue(a.Path, out var key)) keyOfPath[a.Path] = key = PackDetector.PackKeyFor(a.Path);
            a.PackKey = key;
        }
        PackDetector.JoinPacks(cat.Assets, cat.Imported);
        for (int i = 0; i < cat.Assets.Count; i++)
            if (!cat.Assets[i].PackKey.Equals(before[i], StringComparison.OrdinalIgnoreCase)) map.TryAdd(before[i], cat.Assets[i].PackKey);
        var result = new Dictionary<string, PackInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in oldPacks.Values)
        {
            var key = map.GetValueOrDefault(p.Key, p.Key);
            // Two old packs now one (e.g. a folder and its .unitypackage): the one you edited by hand wins.
            if (!result.TryGetValue(key, out var have) || p.UserEdited && !have.UserEdited) { p.Key = key; result[key] = p; }
        }
        foreach (var g in cat.Assets.GroupBy(a => a.PackKey, StringComparer.OrdinalIgnoreCase))
        {
            if (!result.TryGetValue(g.Key, out var p))
                result[g.Key] = p = new PackInfo { Key = g.Key, Name = PackDetector.NiceName(g.Key) };
            p.FileCount = g.Count(a => !(a.Kind is AssetKind.UnityPackage or AssetKind.Archive && !a.IsInContainer));
            p.TotalBytes = g.Where(a => !a.IsInContainer).Sum(a => a.Size);
        }
        var used = cat.Assets.Select(a => a.PackKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        cat.Packs = result.Values.Where(p => used.Contains(p.Key)).OrderBy(p => p.Vendor).ThenBy(p => p.Name).ToList();
    }
}
