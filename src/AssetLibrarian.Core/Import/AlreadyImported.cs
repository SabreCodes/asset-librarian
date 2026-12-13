using System.Text;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using AssetLibrarian.Core.Scanning;

namespace AssetLibrarian.Core.Import;

/// <summary>What to do with a pack that was imported before.</summary>
public enum DuplicateChoice { Skip, Overwrite, MakeCopy }

/// <summary>A pack being imported that matches one already in the library, and why it matched.</summary>
public sealed record DuplicateMatch(ImportedPack Earlier, string Reason);

/// <summary>
/// Spots packs that were imported before, so a batch doesn't quietly make "Pack (2)" copies.
///
/// A pack counts as imported before when an earlier import that still has files in the library (not in _ToDelete)
/// came from the same archive (same file name and size), or has the same author and pack name.
///
/// "Overwrite" never overwrites a file: the earlier pack's files move to _ToDelete (logged, so Put back / Undo
/// restores them), then the new one is imported. "Make a copy" imports into "Pack (2)" as before. Either way the
/// earlier pack's author, tags and licence are filled in, and the licence still needs its own tick.
/// </summary>
public static class AlreadyImported
{
    /// <summary>True while at least one of the import's files is still in the library (not moved to _ToDelete).</summary>
    public static bool StillInLibrary(ImportedPack p, LibraryPaths paths) =>
        p.Files.Append(p.KeptArchive).OfType<string>()
            .Any(f => !PackDetector.InQuarantine(f) && File.Exists(paths.Full(f)));

    /// <summary>The earlier import this pack matches (the newest one when several do), or null.</summary>
    public static DuplicateMatch? Find(PackReview r, Catalogue cat, LibraryPaths paths)
    {
        if (r.ExistingPackId != null) return null; // files added to a pack on purpose
        var file = r.IsLoose || r.OriginalPath != null ? null : Path.GetFileName(r.SourcePath); // a .blend's zip is remade each time
        var name = Norm(r.Name);
        foreach (var p in cat.Imported.OrderByDescending(p => p.ImportedUtc))
        {
            bool sameFile = file != null && r.SourceBytes > 0 && p.SourceBytes == r.SourceBytes
                            && p.SourceName.Equals(file, StringComparison.OrdinalIgnoreCase);
            bool sameName = name.Length > 0 && Norm(p.Name) == name && Norm(p.Vendor) == Norm(r.Vendor);
            if (!sameFile && !sameName) continue;
            if (!StillInLibrary(p, paths)) continue;
            var when = p.ImportedUtc == default ? "" : $", imported {p.ImportedUtc.ToLocalTime():d MMM yyyy}";
            var reason = sameFile
                ? $"Same file as \"{p.Name}\" ({p.SourceName}, same size{when})"
                : $"Same author and name as \"{p.Name}\" by {p.Vendor}{when}";
            return new DuplicateMatch(p, reason);
        }
        return null;
    }

    private static string Norm(string? s) => string.Join(' ', (s ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();

    /// <summary>
    /// Overwrite and Make a copy: fills in the earlier pack's author, where it came from, tags and licence.
    /// The licence is never confirmed for you, and a licence file inside the new pack always wins.
    /// </summary>
    public static void Prefill(PackReview r, ImportedPack earlier, LibraryPaths paths)
    {
        if (!string.IsNullOrWhiteSpace(earlier.Vendor) && earlier.Vendor != "Unknown") r.Vendor = earlier.Vendor;
        if (string.IsNullOrWhiteSpace(r.Origin) && !string.IsNullOrWhiteSpace(earlier.Origin)) r.Origin = earlier.Origin;
        var tags = r.Tags.ToList();
        foreach (var t in earlier.Tags) if (!tags.Contains(t, StringComparer.OrdinalIgnoreCase)) tags.Add(t);
        r.Tags = Tags.WithCredits(tags, r.Vendor, r.Origin);

        if (BatchSettings.HasOwnLicence(r)) return;
        byte[]? bytes = null;
        if (earlier.LicenceFile is { } lf && !lf.Contains(" › ") && File.Exists(paths.Full(lf)))
        {
            try { bytes = File.ReadAllBytes(paths.Full(lf)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        bool known = earlier.Licence is not ("Unknown" or "" or "See licence file");
        if (bytes == null && !known) return; // nothing to fill in: choose it on the review as usual
        r.CopiedLicence = bytes;
        r.CopiedLicenceName = bytes != null ? LicenceFileName(earlier) : null;
        if (known || bytes != null) r.Licence = known ? earlier.Licence : "See licence file";
        r.LicenceCopiedFrom = $"{earlier.Name} (imported before)";
        r.LicenceConfirmed = false; // never confirmed for you
    }

    /// <summary>"Synty - POLYGON X - License.txt" → "License.txt", so the stored copy isn't named twice.</summary>
    private static string LicenceFileName(ImportedPack p)
    {
        var name = Path.GetFileName(p.LicenceFile!);
        var prefix = $"{p.Vendor} - {p.Name} - ";
        return name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && name.Length > prefix.Length ? name[prefix.Length..] : name;
    }

    /// <summary>
    /// What "Overwrite" moves to _ToDelete: the earlier pack's folder (as the Packs page's Delete would), plus any other
    /// file the import recorded (e.g. its Unity package or kept archive). Nothing is touched here.
    /// <paramref name="keep"/>: files being imported now (full paths). One of them may be the old pack's kept archive:
    /// it stays put so it can still be read, and the import itself moves it as usual.
    /// </summary>
    public static DeletePlan PlanReplace(ImportedPack earlier, Catalogue cat, LibraryPaths paths, params string?[] keep)
    {
        var kept = keep.OfType<string>().Where(k => PathSafety.IsInside(k, paths.Root)).Select(paths.Rel)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var plan = new DeletePlan { Label = $"Replaced by a new import of {earlier.Name}" };
        var live = earlier.Files.Append(earlier.KeptArchive).OfType<string>().Where(f => !PackDetector.InQuarantine(f)).ToList();
        // The pack's own folder (Domain/Vendor/Pack): everything the Packs page shows for it.
        var folder = live.Select(PackDetector.PackKeyFor)
            .Where(k => k.Split('/') is { Length: 3 } s && PackDetector.Domains.Contains(s[0], StringComparer.OrdinalIgnoreCase))
            .GroupBy(k => k, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
        if (folder != null && cat.Packs.FirstOrDefault(p => p.Key.Equals(folder, StringComparison.OrdinalIgnoreCase)) is { } pack)
        {
            var whole = LibraryDelete.PlanPack(pack, cat);
            foreach (var f in whole.Files) Add(f);
            foreach (var id in whole.Ids) plan.Ids.Add(id);
        }
        foreach (var f in live) Add(f);
        return plan;

        void Add(string f)
        {
            if (PackDetector.InQuarantine(f) || kept.Contains(f) || plan.Files.Contains(f, StringComparer.OrdinalIgnoreCase)) return;
            var fi = new FileInfo(paths.Full(f));
            if (!fi.Exists) return;
            plan.Files.Add(f);
            plan.Bytes += fi.Length;
            plan.Ids.Add(AssetRecord.MakeId(f, null));
        }
    }

    /// <summary>One line for the pop-up: what the earlier pack holds.</summary>
    public static string Describe(ImportedPack p)
    {
        var sb = new StringBuilder();
        sb.Append(p.Vendor).Append(" · ").Append(p.Files.Count).Append(" file(s)");
        if (p.SourceBytes > 0) sb.Append(" · from ").Append(p.SourceName);
        return sb.ToString();
    }
}
