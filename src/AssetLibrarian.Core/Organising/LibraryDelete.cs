using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Scanning;

namespace AssetLibrarian.Core.Organising;

/// <summary>What deleting some assets or packs would move. Nothing is touched until <see cref="LibraryDelete.Move"/>.</summary>
public sealed class DeletePlan
{
    public string Label { get; set; } = "";
    /// <summary>Library paths of the files that go to _ToDelete.</summary>
    public List<string> Files { get; } = new();
    public long Bytes { get; set; }
    /// <summary>Files that go with a deleted model but are also used by another model: they stay.</summary>
    public List<string> KeptShared { get; } = new();
    /// <summary>Things that can't be deleted on their own (files inside a .unitypackage or zip).</summary>
    public List<string> Skipped { get; } = new();
    /// <summary>Asset ids being deleted, for checking projects.</summary>
    public HashSet<string> Ids { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Delete from the Library or Packs page, like a recycle bin: the files MOVE to
/// _ToDelete/Deleted &lt;time&gt;/ (same drive, instant), recorded in the journal so "Put back" (Undo) restores them.
/// Only <see cref="PurgeBatch"/> on the Delete list page removes them for good, after you confirm.
/// </summary>
public static class LibraryDelete
{
    public const string DeletedPrefix = "Deleted ";

    /// <summary>Selected assets plus the textures/materials that only they use.</summary>
    public static DeletePlan PlanAssets(IEnumerable<AssetRecord> selected, Catalogue cat, GroupIndex? groups)
    {
        var plan = new DeletePlan();
        var byId = cat.Assets.ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase);
        var chosen = selected.ToList();
        foreach (var a in chosen)
        {
            if (a.IsInContainer) { plan.Skipped.Add(a.Path + " › " + a.InnerPath); continue; }
            Add(plan, a);
        }
        // Files that travel with a deleted model go too, unless another (kept) model uses them.
        var deletedMains = chosen.Where(a => !a.IsInContainer).Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var usedElsewhere = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in groups?.All ?? cat.Groups)
            if (!deletedMains.Contains(g.MainId))
                foreach (var id in Members(g)) usedElsewhere.Add(id);
        foreach (var main in deletedMains)
        {
            var g = groups?.GroupFor(main) ?? cat.Groups.FirstOrDefault(x => x.MainId.Equals(main, StringComparison.OrdinalIgnoreCase));
            if (g == null) continue;
            foreach (var id in Members(g))
            {
                if (!byId.TryGetValue(id, out var r) || r.IsInContainer || plan.Ids.Contains(id)) continue;
                if (usedElsewhere.Contains(id)) { if (!plan.KeptShared.Contains(r.Path)) plan.KeptShared.Add(r.Path); continue; }
                Add(plan, r);
            }
        }
        plan.Label = chosen.Count == 1 ? $"Delete {chosen[0].Name}" : $"Delete {chosen.Count} assets";
        return plan;
    }

    /// <summary>Every file of a pack (a .unitypackage or zip counts as one file, with everything inside it).</summary>
    public static DeletePlan PlanPack(PackInfo pack, Catalogue cat)
    {
        var plan = new DeletePlan { Label = $"Delete pack {pack.Name}" };
        foreach (var a in cat.Assets.Where(a => a.PackKey.Equals(pack.Key, StringComparison.OrdinalIgnoreCase)))
        {
            if (a.IsInContainer) { plan.Ids.Add(a.Id); continue; } // goes with its container file
            Add(plan, a);
        }
        return plan;
    }

    /// <summary>Several plans as one (e.g. several picked packs), so they move in one batch and one Put back brings them all back.</summary>
    public static DeletePlan Combine(IEnumerable<DeletePlan> plans, string label)
    {
        var all = new DeletePlan { Label = label };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in plans)
        {
            foreach (var f in p.Files) if (seen.Add(f)) all.Files.Add(f);
            foreach (var id in p.Ids) all.Ids.Add(id);
            foreach (var k in p.KeptShared) if (!all.KeptShared.Contains(k, StringComparer.OrdinalIgnoreCase)) all.KeptShared.Add(k);
            all.Skipped.AddRange(p.Skipped);
            all.Bytes += p.Bytes;
        }
        return all;
    }

    private static IEnumerable<string> Members(AssetGroup g) =>
        g.RelatedIds.Concat(g.Variants?.SelectMany(v => v.TextureIds) ?? Enumerable.Empty<string>())
            .Concat(g.Shapes?.Select(s => s.AssetId) ?? Enumerable.Empty<string>()); // the open book goes with the closed one

    private static void Add(DeletePlan plan, AssetRecord a)
    {
        if (PackDetector.InQuarantine(a.Path) || !plan.Ids.Add(a.Id)) return;
        plan.Files.Add(a.Path);
        plan.Bytes += a.Size;
    }

    /// <summary>Moves the plan's files to _ToDelete/Deleted &lt;time&gt;/, keeping their folders. Returns the journal batch.</summary>
    public static (int Moved, List<MoveFailure> Failures, string Batch) Move(DeletePlan plan, Catalogue cat, LibraryPaths paths, DateTime when)
    {
        var ops = new FileOps(paths);
        var batch = ops.NewBatch();
        var folder = $"{PackDetector.ToDeleteFolder}/{DeletedPrefix}{when:yyyy-MM-dd HH-mm-ss}";
        var failures = new List<MoveFailure>();
        int moved = 0;
        foreach (var f in plan.Files)
        {
            var to = $"{folder}/{f}";
            var err = ops.Move(f, to, batch, plan.Label, cat);
            if (err != null) failures.Add(new MoveFailure { From = f, To = to, Reason = err });
            else moved++;
        }
        ops.RemoveEmptyFolders(plan.Files.Select(f => System.IO.Path.GetDirectoryName(f.Replace('/', System.IO.Path.DirectorySeparatorChar))!.Replace('\\', '/')).Where(d => d.Length > 0));
        cat.RekeyPacks();
        return (moved, failures, batch);
    }

    /// <summary>A batch of moves into _ToDelete that is still there: what the Delete list page shows.</summary>
    public sealed record Bin(string Batch, string Label, DateTime Time, int Files, long Bytes);

    /// <summary>Batches whose files are (still) in _ToDelete, newest first.</summary>
    public static List<Bin> Bins(LibraryPaths paths)
    {
        var ops = new FileOps(paths);
        var journal = ops.ReadJournal();
        var closed = journal.Where(e => e.Op is "undo" or "purge").Select(e => e.Batch).ToHashSet();
        var bins = new List<Bin>();
        foreach (var g in journal.Where(e => e.Op == "move" && !closed.Contains(e.Batch) && e.To != null
                                             && e.To.StartsWith(PackDetector.ToDeleteFolder + "/", StringComparison.OrdinalIgnoreCase)
                                             && !e.To.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
                     .GroupBy(e => e.Batch))
        {
            int n = 0; long bytes = 0;
            foreach (var e in g)
            {
                var fi = new FileInfo(paths.Full(e.To!));
                if (!fi.Exists) continue;
                n++; bytes += fi.Length;
            }
            if (n > 0) bins.Add(new Bin(g.Key, g.First().Label, g.First().Time, n, bytes));
        }
        return bins.OrderByDescending(b => b.Time).ToList();
    }

    /// <summary>
    /// Permanently deletes the files one batch moved into _ToDelete (and their .meta files). Only files inside
    /// _ToDelete are ever touched. Each deletion is written to the journal, then the batch is marked so it
    /// can't be "put back" any more.
    /// </summary>
    public static int PurgeBatch(LibraryPaths paths, string batch, Catalogue? cat = null)
    {
        var ops = new FileOps(paths);
        var root = System.IO.Path.GetFullPath(paths.ToDeleteDir);
        var moves = ops.ReadJournal().Where(e => e.Batch == batch && e.Op == "move" && e.To != null).ToList();
        int n = 0;
        var dirs = new List<string>();
        foreach (var m in moves)
        {
            var full = paths.Full(m.To!);
            if (!PathSafety.IsInside(full, root) || !File.Exists(full)) continue;
            ops.Log(new JournalEntry { Batch = batch, Label = "Delete permanently", Time = DateTime.Now, Op = "delete", From = m.To });
            File.SetAttributes(full, FileAttributes.Normal);
            File.Delete(full);
            dirs.Add(System.IO.Path.GetDirectoryName(m.To!.Replace('/', System.IO.Path.DirectorySeparatorChar))!.Replace('\\', '/'));
            if (!m.To!.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) n++;
        }
        ops.Log(new JournalEntry { Batch = batch, Label = "Deleted permanently", Time = DateTime.Now, Op = "purge" });
        ops.RemoveEmptyFolders(dirs.Where(d => d.Length > 0));
        if (cat != null)
        {
            var gone = moves.Select(m => m.To!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            cat.Assets.RemoveAll(a => gone.Contains(a.Path));
            cat.RekeyPacks();
        }
        return n;
    }

    /// <summary>Files and size under a folder inside _ToDelete.</summary>
    public static (int Files, long Bytes) FolderSize(string dir)
    {
        if (!Directory.Exists(dir)) return (0, 0);
        var files = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Select(f => new FileInfo(f)).ToList();
        return (files.Count, files.Sum(f => f.Length));
    }

    /// <summary>Permanently deletes a folder's files, only if the folder is inside _ToDelete. Logged in the journal.</summary>
    public static int PurgeFolder(LibraryPaths paths, string dir)
    {
        var root = System.IO.Path.GetFullPath(paths.ToDeleteDir);
        var full = System.IO.Path.GetFullPath(dir);
        if (!PathSafety.IsInside(full, root) || string.Equals(full.TrimEnd('/', '\\'), root.TrimEnd('/', '\\'), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Only folders inside _ToDelete can be deleted.");
        var ops = new FileOps(paths);
        var batch = ops.NewBatch();
        int n = 0;
        foreach (var f in Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories).ToList())
        {
            ops.Log(new JournalEntry { Batch = batch, Label = "Delete permanently", Time = DateTime.Now, Op = "delete", From = paths.Rel(f) });
            File.SetAttributes(f, FileAttributes.Normal);
            File.Delete(f);
            n++;
        }
        foreach (var d in Directory.EnumerateDirectories(full, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length).Append(full))
            if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d);
        return n;
    }
}
