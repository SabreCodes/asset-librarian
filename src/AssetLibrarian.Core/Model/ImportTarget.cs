namespace AssetLibrarian.Core.Model;

/// <summary>
/// Which library an import goes to, and which libraries still need their first scan. Importing needs the target
/// library scanned (to spot packs already there), but never the others, so a big library elsewhere doesn't hold up
/// an import into a new, empty one.
/// </summary>
public static class ImportTarget
{
    /// <summary>True when the library has been scanned at least once (its catalogue is saved inside it).</summary>
    public static bool IsScanned(string root) => File.Exists(new LibraryPaths(root).CatalogueFile);

    /// <summary>
    /// The library to suggest for "Import" at the end of setup: the first library added during this setup that has
    /// never been scanned (the one you just made for this), otherwise the main library.
    /// </summary>
    public static string Suggest(IReadOnlyList<string> libraries, string main, IEnumerable<string> addedNow, Func<string, bool>? isScanned = null)
    {
        isScanned ??= IsScanned;
        var added = addedNow.ToList();
        var fresh = libraries.FirstOrDefault(l => added.Any(a => AppSettings.SamePath(a, l)) && Directory.Exists(l) && !isScanned(l));
        return fresh ?? main;
    }

    /// <summary>The libraries in the list that exist on disk but have never been scanned.</summary>
    public static List<string> NotScanned(IEnumerable<string> libraries, Func<string, bool>? isScanned = null)
    {
        isScanned ??= IsScanned;
        return libraries.Where(l => Directory.Exists(l) && !isScanned(l)).ToList();
    }
}
