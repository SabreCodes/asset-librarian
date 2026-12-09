using AssetLibrarian.Core.Model;

namespace AssetLibrarian.Core.Organising;

/// <summary>One imported pack whose Author/ and Vendor/ tags would change.</summary>
public sealed record CreditTagChange(ImportedPack Pack, List<string> Removed, List<string> Added, int Files);

/// <summary>
/// Packs imported before Author/ tags existed were tagged "Vendor/&lt;who made it&gt;". This works out the new tags
/// (Author/&lt;who made it&gt;, Vendor/&lt;where it came from&gt;) for a preview, and applies them to the pack and its files.
/// Only tags change: no file is moved.
/// </summary>
public static class CreditTagFix
{
    public static List<CreditTagChange> Plan(Catalogue cat)
    {
        var list = new List<CreditTagChange>();
        foreach (var p in cat.Imported)
        {
            var now = Tags.WithCredits(p.Tags, p.Vendor, p.Origin);
            var removed = p.Tags.Except(now, StringComparer.OrdinalIgnoreCase).ToList();
            var added = now.Except(p.Tags, StringComparer.OrdinalIgnoreCase).ToList();
            if (removed.Count == 0 && added.Count == 0) continue;
            var files = p.Files.ToHashSet(StringComparer.OrdinalIgnoreCase);
            list.Add(new CreditTagChange(p, removed, added, cat.Assets.Count(a => files.Contains(a.Path))));
        }
        return list;
    }

    /// <summary>Applies the changes; returns how many files got new tags.</summary>
    public static int Apply(Catalogue cat, IEnumerable<CreditTagChange> changes)
    {
        int n = 0;
        foreach (var c in changes)
        {
            c.Pack.Tags = Tags.WithCredits(c.Pack.Tags, c.Pack.Vendor, c.Pack.Origin);
            var files = c.Pack.Files.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var a in cat.Assets.Where(a => files.Contains(a.Path)))
            {
                var t = Tags.WithCredits(a.Tags, c.Pack.Vendor, c.Pack.Origin);
                if (!t.SequenceEqual(a.Tags)) { a.Tags = t; n++; }
            }
        }
        return n;
    }
}
