using System.Text.RegularExpressions;
using AssetLibrarian.Core.Model;

namespace AssetLibrarian.Core.Scanning;

/// <summary>
/// Source files: what you edit in another program rather than drop into a game. They get their own Source page,
/// so the Library only lists what you use. A file counts as source when it is
///  - an editable original (.blend, .psd, .max, .ma, .mb, .spp, .sbsar, .kra, .xcf, .ai, .ztl: <see cref="AssetKind.SourceArt"/>),
///  - inside a pack's _Source folder (where the import keeps Synty-style SourceFiles), or a "SourceFiles" folder or zip,
///  - or a .blend parked in _Blend Sources by "Split all .blends" (that folder isn't scanned; <see cref="ListBlendSources"/> reads it).
/// </summary>
public static partial class SourceFiles
{
    public static bool IsSource(AssetRecord a)
    {
        if (a.Kind == AssetKind.SourceArt) return true;
        if (InSourceFolder(a.Path, a.InnerPath == null)) return true;
        return a.InnerPath != null && InSourceFolder(a.InnerPath, true);
    }

    /// <summary>True when a folder on the path is a source folder ("_Source", "Source", "SourceFiles", "POLYGON_X_SourceFiles"...),
    /// or the file itself is a source-files zip. <paramref name="lastIsFile"/> says whether the last part is a file name.</summary>
    public static bool InSourceFolder(string path, bool lastIsFile)
    {
        var parts = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return false;
        if (parts[0].Equals(PackDetector.BlendSourcesFolder, StringComparison.OrdinalIgnoreCase)) return true;
        int folders = lastIsFile ? parts.Length - 1 : parts.Length;
        for (int i = 0; i < folders; i++)
            if (IsSourceFolderName(parts[i])) return true;
        // A Synty-style "X_SourceFiles.zip" (or .rar/.7z) next to the pack's other files.
        var last = parts[^1];
        return lastIsFile && Classifier.Classify(last) == AssetKind.Archive && SourceFilesName().IsMatch(System.IO.Path.GetFileNameWithoutExtension(last));
    }

    public static bool IsSourceFolderName(string name) =>
        name.Equals("_Source", StringComparison.OrdinalIgnoreCase) || name.Equals("Source", StringComparison.OrdinalIgnoreCase)
        || SourceFilesName().IsMatch(name);

    /// <summary>The .blend files that "Split all .blends" moved into _Blend Sources. The scanner leaves that folder out
    /// (so tidy-up, duplicates and exports never touch them); the Source page lists them from here. Each one's pack is
    /// the pack it was in before it was parked.</summary>
    public static List<AssetRecord> ListBlendSources(LibraryPaths paths)
    {
        var list = new List<AssetRecord>();
        var dir = System.IO.Path.Combine(paths.Root, PackDetector.BlendSourcesFolder);
        if (!Directory.Exists(dir)) return list;
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System };
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(dir, "*", opts).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return list; }
        foreach (var full in files)
        {
            var fi = new FileInfo(full);
            if (Classifier.IsIgnored(fi.Name)) continue;
            var rel = System.IO.Path.GetRelativePath(paths.Root, full).Replace('\\', '/');
            var before = rel[(PackDetector.BlendSourcesFolder.Length + 1)..];
            list.Add(new AssetRecord
            {
                Id = rel, Path = rel, Name = fi.Name, Extension = fi.Extension.ToLowerInvariant(), Kind = Classifier.Classify(rel),
                Size = fi.Length, Modified = fi.LastWriteTimeUtc, PackKey = PackDetector.PackKeyFor(before),
            });
        }
        return list.OrderBy(a => a.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    [GeneratedRegex(@"source[ _-]?files?$", RegexOptions.IgnoreCase)]
    private static partial Regex SourceFilesName();
}
