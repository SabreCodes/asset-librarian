using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Scanning;

namespace AssetLibrarian.Core.Organising;

/// <summary>One licence that _Licenses holds more than once: the copy that stays, and the extra copies.</summary>
/// <param name="Keep">Library path of the copy every pack will point at, e.g. "_Licenses/Synty EULA licence.txt".</param>
/// <param name="Extras">Library paths of the other copies, which go to _ToDelete.</param>
/// <param name="Packs">How many imported packs point at any of these copies now.</param>
public sealed record LicenceDuplicate(string Keep, List<string> Extras, int Packs);

/// <summary>What a licence clean-up did.</summary>
public sealed class LicenceDedupeResult
{
    public string Batch = "";
    public int Moved;
    public int Repointed;
    public List<string> Problems = new();
}

/// <summary>
/// Finds licences that _Licenses holds more than once (same text, see <see cref="LicenceStore.ContentKey"/>), points
/// every pack at one copy, and moves the extra copies to _ToDelete/Duplicate licences. Nothing is deleted and nothing
/// is overwritten; every move and re-link is in the journal, so Undo (or Put back on the Delete list) restores both.
/// </summary>
public static class LicenceDedupe
{
    public const string BinFolder = PackDetector.ToDeleteFolder + "/Duplicate licences";
    public const string Label = "Licence clean-up";

    /// <summary>Lists the duplicates without changing anything. Biggest groups first.</summary>
    public static List<LicenceDuplicate> Plan(Catalogue cat, LibraryPaths paths)
    {
        var dir = System.IO.Path.Combine(paths.Root, PackDetector.LicensesFolder);
        if (!Directory.Exists(dir)) return new();
        var byKey = new Dictionary<string, List<string>>();
        foreach (var f in Directory.EnumerateFiles(dir))
        {
            try
            {
                var key = LicenceStore.ContentKey(File.ReadAllBytes(f), f);
                if (!byKey.TryGetValue(key, out var list)) byKey[key] = list = new();
                list.Add(System.IO.Path.GetFileName(f));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        var result = new List<LicenceDuplicate>();
        foreach (var names in byKey.Values.Where(v => v.Count > 1))
        {
            var ordered = names.OrderBy(LicenceStore.KeepOrder).Select(n => $"{PackDetector.LicensesFolder}/{n}").ToList();
            var all = ordered.ToHashSet(StringComparer.OrdinalIgnoreCase);
            int packs = cat.Imported.Count(i => i.LicenceFile != null && all.Contains(i.LicenceFile));
            result.Add(new LicenceDuplicate(ordered[0], ordered.Skip(1).ToList(), packs));
        }
        return result.OrderByDescending(d => d.Extras.Count).ThenBy(d => d.Keep, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Points everything at the kept copy and moves the extra copies to _ToDelete. One Undo batch.</summary>
    public static LicenceDedupeResult Apply(IEnumerable<LicenceDuplicate> plan, Catalogue cat, LibraryPaths paths, DateTime now)
    {
        var ops = new FileOps(paths);
        var res = new LicenceDedupeResult { Batch = ops.NewBatch() };
        foreach (var d in plan)
        {
            if (!File.Exists(paths.Full(d.Keep))) { res.Problems.Add($"Skipped {d.Keep}: it's no longer there."); continue; }
            var keepBytes = File.ReadAllBytes(paths.Full(d.Keep));
            foreach (var extra in d.Extras)
            {
                var full = paths.Full(extra);
                if (!File.Exists(full)) { res.Problems.Add($"Skipped {extra}: it's no longer there."); continue; }
                // Checked again right before the move, in case either file changed since the preview.
                if (LicenceStore.ContentKey(File.ReadAllBytes(full), full) != LicenceStore.ContentKey(keepBytes, d.Keep))
                { res.Problems.Add($"Skipped {extra}: it's no longer the same as {d.Keep}."); continue; }

                var name = System.IO.Path.GetFileName(extra);
                var to = $"{BinFolder}/{name}";
                for (int i = 2; File.Exists(paths.Full(to)); i++)
                    to = $"{BinFolder}/{System.IO.Path.GetFileNameWithoutExtension(name)} ({i}){System.IO.Path.GetExtension(name)}";
                // No catalogue here: links must follow the licence to the kept copy, not to _ToDelete.
                var err = ops.Move(extra, to, res.Batch, Label);
                if (err != null) { res.Problems.Add($"Couldn't move {extra}: {err}"); continue; }
                res.Moved++;
                res.Repointed += Repoint(cat, ops, res.Batch, extra, d.Keep, now);
            }
        }
        Scanner.ApplyLicenceLinks(cat);
        return res;
    }

    /// <summary>Moves every reference from one licence file to another and journals it so Undo can move it back.</summary>
    private static int Repoint(Catalogue cat, FileOps ops, string batch, string from, string to, DateTime now)
    {
        int n = 0;
        foreach (var link in cat.LicenceLinks.Where(l => l.File.Equals(from, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            ops.Log(new JournalEntry { Batch = batch, Label = Label, Time = now, Op = "relink", From = from, To = to,
                                       LinkLabel = link.Label, LinkVendor = link.Vendor, Members = link.Members.ToList() });
            cat.LicenceLinks.Remove(link);
            LicenceStore.Link(cat, to, link.Label, link.Vendor, link.Members);
            n++;
        }
        var imported = cat.Imported.Where(i => from.Equals(i.LicenceFile, StringComparison.OrdinalIgnoreCase)).ToList();
        if (imported.Count > 0)
        {
            ops.Log(new JournalEntry { Batch = batch, Label = Label, Time = now, Op = "relink", From = from, To = to,
                                       ImportIds = imported.Select(i => i.Id).ToList() });
            foreach (var i in imported) i.LicenceFile = to;
            n += imported.Count;
        }
        foreach (var p in cat.Packs.Where(p => from.Equals(p.LicenceFile, StringComparison.OrdinalIgnoreCase))) p.LicenceFile = to;
        return n;
    }

    /// <summary>Undoes one "relink" journal entry: the packs it moved point at the original licence file again.</summary>
    internal static void Revert(Catalogue cat, JournalEntry e)
    {
        if (e.From == null || e.To == null) return;
        if (e.Members is { Count: > 0 } members)
        {
            var gone = members.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var link = cat.LicenceLinks.FirstOrDefault(l => l.File.Equals(e.To, StringComparison.OrdinalIgnoreCase) && l.Label == e.LinkLabel
                                                            && string.Equals(l.Vendor ?? "", e.LinkVendor ?? "", StringComparison.OrdinalIgnoreCase));
            if (link != null)
            {
                link.Members.RemoveAll(gone.Contains);
                if (link.Members.Count == 0) cat.LicenceLinks.Remove(link);
            }
            LicenceStore.Link(cat, e.From, e.LinkLabel ?? "Unknown", e.LinkVendor, members);
        }
        if (e.ImportIds is { Count: > 0 } ids)
            foreach (var i in cat.Imported.Where(i => ids.Contains(i.Id) && e.To.Equals(i.LicenceFile, StringComparison.OrdinalIgnoreCase)))
                i.LicenceFile = e.From;
    }
}
