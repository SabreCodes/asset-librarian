using System.Text.RegularExpressions;
using AssetLibrarian.Core.Preview;

namespace AssetLibrarian.Core.Blender;

/// <summary>
/// Numbered copies of one model in a .blend: "Plank.1" and "Plank.002" are both "Plank". Only a dot and a number
/// count, because that is how Blender names a copy. "Scroll-2", "Plank_03" or "SM_Prop_04" are usually different
/// models that someone numbered on purpose, so they are left alone.
/// Used to pre-fill the Merge box on the .blend screen. Nothing is merged until the user clicks Merge.
/// </summary>
public static class PartNames
{
    private static readonly Regex Numbered = new(@"^(?<base>.*?[^.\s])\.(?<n>\d+)$", RegexOptions.Compiled);

    /// <summary>The name without its number, and the number (null when the name doesn't end in one).</summary>
    public static (string Base, int? Number) Split(string name)
    {
        var t = name.Trim();
        var m = Numbered.Match(t);
        if (!m.Success || !int.TryParse(m.Groups["n"].Value, out var n)) return (t, null);
        return (m.Groups["base"].Value, n);
    }

    /// <summary>
    /// The model a numbered part should merge into: the plain name ("Plank") if there is one, otherwise the
    /// lowest-numbered one. Null for a name without a number, and for the one that is itself the target.
    /// </summary>
    public static string? MergeTarget(string name, IEnumerable<string> all)
    {
        var (b, n) = Split(name);
        if (n == null) return null;
        var same = all.Where(x => !string.Equals(x, name, StringComparison.Ordinal))
                      .Select(x => (Name: x, Parts: Split(x)))
                      .Where(x => string.Equals(x.Parts.Base, b, StringComparison.OrdinalIgnoreCase))
                      .ToList();
        var plain = same.FirstOrDefault(x => x.Parts.Number == null);
        if (plain.Name != null) return plain.Name;
        var lowest = same.OrderBy(x => x.Parts.Number).ThenBy(x => x.Name, NaturalOrder.Instance).FirstOrDefault();
        if (lowest.Name == null) return null;
        if (lowest.Parts.Number > n || (lowest.Parts.Number == n && NaturalOrder.Instance.Compare(lowest.Name, name) > 0)) return null;
        return lowest.Name;
    }

    /// <summary>Every part that has a merge target, with it.</summary>
    public static List<(string From, string Into)> Suggestions(IReadOnlyCollection<string> names) =>
        names.Select(n => (From: n, Into: MergeTarget(n, names))).Where(x => x.Into != null).Select(x => (x.From, x.Into!)).ToList();
}
