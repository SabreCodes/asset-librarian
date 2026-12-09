using System.Text.RegularExpressions;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Scanning;

namespace AssetLibrarian.Core.Import;

/// <summary>
/// Finds a pack's icon or preview picture (the "Icon.png", "Preview.jpg" or cover image stores ship next to the
/// assets), so the import review can show it as soon as the pack opens. Only a guess for the preview: nothing is saved.
/// </summary>
public static class PackIcon
{
    private static readonly (string Word, int Score)[] Words =
    {
        ("icon", 10), ("preview", 9), ("thumbnail", 8), ("thumb", 8), ("cover", 7), ("screenshot", 6),
        ("promo", 5), ("banner", 5), ("splash", 5), ("keyart", 5), ("showcase", 5), ("overview", 5),
    };

    private static readonly Regex Split = new(@"[^A-Za-z0-9]+|(?<=[a-z0-9])(?=[A-Z])", RegexOptions.Compiled);

    /// <summary>The name split into lower-case words ("POLYGON_FarmIcon" → polygon, farm, icon).</summary>
    public static List<string> WordsOf(string fileName) =>
        Split.Split(Path.GetFileNameWithoutExtension(fileName)).Where(w => w.Length > 0).Select(w => w.ToLowerInvariant()).ToList();

    /// <summary>True when the name says it's a pack picture (icon, preview, screenshot...), not a texture for a model.</summary>
    public static bool IsPicture(string fileName)
    {
        var words = WordsOf(fileName);
        return Words.Any(w => words.Contains(w.Word));
    }

    /// <summary>
    /// The best icon or preview picture among the pack's files, or null. It must be a previewable image near the top of the
    /// pack (at most one folder down) whose name says what it is. A UI icon set (many files called "icon...") only counts its
    /// top-level picture, so a pack of icons doesn't open on a random one.
    /// </summary>
    public static ReviewEntry? Find(IEnumerable<ReviewEntry> entries)
    {
        var images = entries.Where(e => e.Role != EntryRole.Junk && Classifier.IsPreviewableImage(Path.GetExtension(e.Name))).ToList();
        var scored = new List<(ReviewEntry Entry, int Score, int Depth)>();
        foreach (var e in images)
        {
            var words = WordsOf(e.Name);
            int score = Words.Where(w => words.Contains(w.Word)).Select(w => w.Score).DefaultIfEmpty(0).Max();
            if (score == 0) continue;
            int depth = (e.Inner.Length > 0 ? e.Inner : e.Path).Replace('\\', '/').Count(c => c == '/');
            if (depth > 1) continue;
            scored.Add((e, score, depth));
        }
        // Lots of "icon" pictures: it's an icon set, not a pack icon. Keep only what sits at the very top.
        if (scored.Count > 4) scored = scored.Where(s => s.Depth == 0).ToList();
        return scored.OrderByDescending(s => s.Score).ThenBy(s => s.Depth).ThenByDescending(s => s.Entry.Size)
            .ThenBy(s => s.Entry.Path, StringComparer.OrdinalIgnoreCase).Select(s => s.Entry).FirstOrDefault();
    }
}
