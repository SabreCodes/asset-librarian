using AssetLibrarian.Core.Model;

namespace AssetLibrarian.Core.Import;

/// <summary>
/// Packs often ship each model in several formats (Crate-00.fbx and Crate-00.obj). These find the formats that overlap
/// and keep just one of them with one click.
/// </summary>
public static class FormatChoice
{
    private static string Base(ReviewEntry e) => System.IO.Path.GetFileNameWithoutExtension(e.Name).ToLowerInvariant();
    private static string Ext(ReviewEntry e) => System.IO.Path.GetExtension(e.Name).ToLowerInvariant();

    private static IEnumerable<IGrouping<string, ReviewEntry>> Overlaps(IEnumerable<ReviewEntry> entries) =>
        entries.Where(e => e.Role == EntryRole.Asset && e.Kind == AssetKind.Model)
            .GroupBy(Base).Where(g => g.Select(Ext).Distinct().Count() > 1);

    /// <summary>Model formats that share at least one model name with another format, with how many models each has (e.g. ".fbx" 20).</summary>
    public static List<(string Ext, int Count)> Formats(IEnumerable<ReviewEntry> entries) =>
        Overlaps(entries).SelectMany(g => g.Select(Ext).Distinct())
            .GroupBy(x => x).Select(g => (g.Key, g.Count())).OrderByDescending(x => x.Item2).ThenBy(x => x.Key).ToList();

    /// <summary>
    /// Wherever a model comes in <paramref name="ext"/>, unticks its copies in the other formats (and their .mtl files).
    /// Models that only exist in another format are left as they are. Returns how many files were unticked.
    /// </summary>
    public static int KeepOnly(IReadOnlyList<ReviewEntry> entries, string ext)
    {
        ext = ext.ToLowerInvariant();
        var dropped = new HashSet<string>();
        int n = 0;
        foreach (var g in Overlaps(entries).Where(g => g.Any(e => Ext(e) == ext)))
            foreach (var e in g.Where(e => Ext(e) != ext))
            {
                if (e.Include) { e.Include = false; n++; }
                if (Ext(e) == ".obj") dropped.Add(Base(e));
            }
        foreach (var mtl in entries.Where(e => Ext(e) == ".mtl" && dropped.Contains(Base(e)) && e.Include)) { mtl.Include = false; n++; }
        return n;
    }

    /// <summary>The section a file is shown under in the import review.</summary>
    public static string Section(ReviewEntry e) => e.Role switch
    {
        EntryRole.Licence or EntryRole.Link => "Licences and notes",
        EntryRole.Source => "Source files",
        _ => e.Kind switch
        {
            AssetKind.Model => "Models",
            AssetKind.SourceArt when e.Name.EndsWith(".blend", StringComparison.OrdinalIgnoreCase) => "Models",
            AssetKind.SourceArt => "Source files",
            AssetKind.Texture => "Textures",
            AssetKind.Material or AssetKind.Shader => "Materials",
            AssetKind.Audio => "Sounds",
            AssetKind.Animation or AssetKind.AnimatorController => "Animations",
            AssetKind.UnityPackage => "Unity packages",
            AssetKind.Prefab or AssetKind.Scene => "Prefabs and scenes",
            AssetKind.Video => "Video",
            AssetKind.Document or AssetKind.Spreadsheet => "Documents",
            _ => "Other",
        },
    };

    public static readonly string[] SectionOrder =
    {
        "Licences and notes", "Models", "Textures", "Materials", "Sounds", "Animations", "Unity packages",
        "Prefabs and scenes", "Video", "Documents", "Source files", "Other",
    };
}
