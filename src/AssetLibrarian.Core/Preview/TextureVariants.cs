using System.Text.RegularExpressions;

namespace AssetLibrarian.Core.Preview;

/// <summary>
/// Which colour textures are variations of the one a model uses: the same name with only the variant part changed, e.g.
/// <c>Polygon_Texture_01_A</c> → <c>Polygon_Texture_02_C</c>, <c>Barrel_Red</c> → <c>Barrel_Blue</c>, <c>OldPaper</c> →
/// <c>OldPaper_2</c>. Other textures of the same pack (decals, other atlases) are not variations, so the preview's
/// Texture picker leaves them out.
/// </summary>
public static partial class TextureVariants
{
    // Parts at the end of a name that mark a variant: a letter (A, B, C), a short number (01, 2), a colour or shade word.
    [GeneratedRegex(@"^(?:[a-z]|\d{1,2}|v\d{1,2}|var\d*|variant\d*|alt\d*|red|blue|green|yellow|orange|purple|pink|black|white|grey|gray|brown|gold|silver|bronze|cyan|teal|dark|light|clean|dirty|old|new|worn)$", RegexOptions.IgnoreCase)]
    private static partial Regex VariantPart();

    [GeneratedRegex(@"[ _\-.]+")]
    private static partial Regex Separators();

    /// <summary>The name without its variant parts, lower case ("polygon_texture" for Polygon_Texture_01_A.png).</summary>
    public static string Family(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName.Replace('\\', '/'));
        var parts = Separators().Split(stem).Where(p => p.Length > 0).ToList();
        while (parts.Count > 1 || parts.Count == 1 && GluedTail().IsMatch(parts[0]))
        {
            var last = parts[^1];
            if (parts.Count > 1 && VariantPart().IsMatch(last)) { parts.RemoveAt(parts.Count - 1); continue; }
            // "OldPaper2", "Texture01A": the variant is stuck on the end without a separator.
            var glued = GluedTail().Match(last);
            if (!glued.Success) break;
            parts[^1] = last[..glued.Index];
        }
        return string.Join("_", parts).ToLowerInvariant();
    }

    // A short number, or a number and a capital letter, stuck on the end of a word ("Paper2", "Texture01A").
    [GeneratedRegex(@"(?<=[A-Za-z]{3})(?:\d{1,2}[A-Z]?)$")]
    private static partial Regex GluedTail();

    /// <summary>True when <paramref name="other"/> is a variation of <paramref name="used"/> (or the same texture).</summary>
    public static bool AreVariations(string used, string other)
    {
        var f = Family(used);
        return f.Length > 0 && f == Family(other);
    }

    /// <summary>
    /// The variations of the textures a model uses, out of <paramref name="candidates"/>: the used ones first, then the
    /// rest by name. Only colour textures. Empty when the model uses no texture.
    /// </summary>
    public static List<T> Of<T>(IReadOnlyCollection<string> usedNames, IEnumerable<T> candidates, Func<T, string> name)
    {
        var families = usedNames.Where(n => !string.IsNullOrWhiteSpace(n)).Select(Family).Where(f => f.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (families.Count == 0) return new();
        var used = usedNames.Select(n => Path.GetFileName(n.Replace('\\', '/'))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return candidates
            .Where(c => TextureGuess.LooksLikeColour(name(c)) && families.Contains(Family(name(c))))
            .OrderBy(c => used.Contains(Path.GetFileName(name(c).Replace('\\', '/'))) ? 0 : 1)
            .ThenBy(c => Path.GetFileName(name(c).Replace('\\', '/')), StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// True when a texture picker makes no sense for this model: no mesh shows a texture and every mesh either has a colour
    /// of its own (set in its material) or no UV coordinates to put a texture on. A colour palette offered for such a
    /// model would only show it wrongly.
    /// </summary>
    public static bool PlainColourOnly(PreviewModel m) =>
        m.Meshes.Count > 0 && m.Meshes.All(x => x.Texture == null && (x.HasOwnColour || x.Uvs == null));
}
