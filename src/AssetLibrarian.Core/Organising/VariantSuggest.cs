using System.Text.RegularExpressions;
using AssetLibrarian.Core.Model;

namespace AssetLibrarian.Core.Organising;

/// <summary>
/// Suggests models that are probably other versions of one model: same pack, same folder, and names that share most
/// of their words ("Crate_Wood_A" and "Crate_Wood_B", "Book_Closed" and "Book_Open").
/// </summary>
public static class VariantSuggest
{
    private static readonly Regex Split = new(@"[\s_\-.()]+|(?<=[a-z])(?=[A-Z])", RegexOptions.Compiled);

    public static List<string> Words(string file) =>
        Split.Split(Path.GetFileNameWithoutExtension(file)).Where(w => w.Length > 0 && !Regex.IsMatch(w, @"^\d+$"))
            .Select(w => w.ToLowerInvariant()).Select(w => w.Length > 3 && w.EndsWith('s') ? w[..^1] : w).ToList();

    /// <summary>How alike two models look by name, place and pack (0 = nothing in common).</summary>
    public static double Score(AssetRecord main, AssetRecord other)
    {
        double score = 0;
        if (main.PackKey.Length > 0 && main.PackKey.Equals(other.PackKey, StringComparison.OrdinalIgnoreCase)) score += 2;
        if (string.Equals(Path.GetDirectoryName(main.InnerPath ?? main.Path), Path.GetDirectoryName(other.InnerPath ?? other.Path), StringComparison.OrdinalIgnoreCase)) score += 1;
        var a = Words(main.Name); var b = Words(other.Name);
        if (a.Count > 0 && b.Count > 0)
        {
            int shared = a.Intersect(b).Count();
            score += 6.0 * shared / Math.Max(a.Count, b.Count);
            if (a[0] == b[0]) score += 1;
        }
        return score;
    }

    /// <summary>The best candidates for <paramref name="main"/>, best first, leaving out weak matches.</summary>
    public static List<(AssetRecord Asset, double Score)> Suggest(AssetRecord main, IEnumerable<AssetRecord> candidates, int max = 20, double atLeast = 4) =>
        candidates.Where(c => !c.Id.Equals(main.Id, StringComparison.OrdinalIgnoreCase))
            .Select(c => (c, Score(main, c))).Where(x => x.Item2 >= atLeast)
            .OrderByDescending(x => x.Item2).ThenBy(x => x.c.Name, StringComparer.OrdinalIgnoreCase).Take(max).ToList();
}
