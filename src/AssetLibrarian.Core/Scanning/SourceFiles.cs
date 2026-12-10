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
    /// <summary>Like <see cref="IsSource(AssetRecord)"/>, and every file of a pack marked as all source files
    /// (<paramref name="sourcePacks"/>: keys of packs whose <see cref="PackInfo.IsSourceOnly"/> is set), apart from Unity packages.</summary>
    public static bool IsSource(AssetRecord a, IReadOnlySet<string>? sourcePacks) =>
        IsSource(a) || (sourcePacks != null && sourcePacks.Contains(a.PackKey) && Classifier.Classify(a.Path) != AssetKind.UnityPackage);

    /// <summary>Keys of the packs whose files are all source files.</summary>
    public static HashSet<string> SourcePackKeys(Catalogue cat) =>
        cat.Packs.Where(p => p.IsSourceOnly).Select(p => p.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Guesses which packs are all source files: a pack imported from a source-files download ("POLYGON_Generic_SourceFiles.zip")
    /// or whose own name says so, as long as it has no Unity package. Your own choice (<see cref="PackInfo.SourceOnly"/>) always wins.
    /// </summary>
    public static void MarkSourcePacks(Catalogue cat)
    {
        var fromImport = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ip in cat.Imported.Where(i => IsSourceFilesName(System.IO.Path.GetFileNameWithoutExtension(i.SourceName))))
            foreach (var f in ip.Files) fromImport.Add(f);
        var byPack = cat.Assets.Where(a => !a.IsInContainer).GroupBy(a => a.PackKey, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        foreach (var p in cat.Packs)
        {
            var files = byPack.GetValueOrDefault(p.Key) ?? new();
            bool package = files.Any(a => a.Kind == AssetKind.UnityPackage);
            p.SourceOnlyGuess = !package && files.Count > 0
                && (files.Any(a => fromImport.Contains(a.Path)) || IsSourceFilesName(p.Key.Split('/')[^1]));
        }
    }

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
        return lastIsFile && Classifier.Classify(last) == AssetKind.Archive && IsSourceFilesName(System.IO.Path.GetFileNameWithoutExtension(last));
    }

    public static bool IsSourceFolderName(string name) =>
        // Every match has "source" in it: checking that first skips the word split for nearly every folder (it runs per file).
        name.Contains("source", StringComparison.OrdinalIgnoreCase)
        && (name.Trim().TrimStart('_').ToLowerInvariant() is "source" or "sources" || IsSourceFilesName(name));

    /// <summary>"SourceFiles", "Source_Files", "POLYGON_Generic_SourceFiles_v2", "SOURCE FILES"... but not "ResourceFiles".</summary>
    public static bool IsSourceFilesName(string name)
    {
        if (!name.Contains("source", StringComparison.OrdinalIgnoreCase)) return false;
        var words = Words(name);
        for (int i = 0; i < words.Count; i++)
        {
            if (words[i] is "sourcefiles" or "sourcefile") return true;
            if (words[i] == "source" && i + 1 < words.Count && words[i + 1] is "files" or "file") return true;
        }
        return false;
    }

    /// <summary>True when the name has the word "Source" or "Sources" in it, or says source files ("Adult_Face_Plates_Source.zip").</summary>
    public static bool HasSourceWord(string name) => IsSourceFilesName(name) || Words(name).Any(w => w is "source" or "sources");

    /// <summary>Words of a file or folder name, lower case: split on spaces, _ - . and camel case ("GenericSourceFiles" is generic, source, files).</summary>
    internal static List<string> Words(string name) =>
        WordPattern().Matches(name).Select(m => m.Value.ToLowerInvariant()).ToList();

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

    /// <summary>Packs that only have parked .blend files left (Split all moved their only file out, so the scan no longer
    /// has a record for them). Made up from the pack keys so the Source page can still pick them; not saved anywhere.</summary>
    public static List<PackInfo> ParkedOnlyPacks(IEnumerable<AssetRecord> parked, IEnumerable<PackInfo> known)
    {
        var have = known.Select(p => p.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var list = new List<PackInfo>();
        foreach (var g in parked.Where(a => !have.Contains(a.PackKey)).GroupBy(a => a.PackKey, StringComparer.OrdinalIgnoreCase))
        {
            var segs = g.Key.Split('/');
            bool organised = segs.Length == 3 && PackDetector.Domains.Contains(segs[0], StringComparer.OrdinalIgnoreCase);
            list.Add(new PackInfo
            {
                Key = g.Key, Name = PackDetector.NiceName(g.Key),
                Vendor = organised ? segs[1] : "Unknown", Domain = organised ? segs[0] : "Mixed",
                SourceType = "Parked .blend only", FileCount = g.Count(), TotalBytes = g.Sum(a => a.Size),
            });
        }
        return list;
    }

    [GeneratedRegex(@"[A-Z]+(?![a-z])|[A-Z]?[a-z]+|[0-9]+")]
    private static partial Regex WordPattern();
}
