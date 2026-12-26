using AssetLibrarian.Core.Import;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using AssetLibrarian.Core.Scanning;
using SharpCompress.Archives;
using SharpCompress.Common;

namespace AssetLibrarian.Core.Projects;

public enum ImportLicenceState { Known, NotConfirmed, Restricted }

/// <summary>What's known about the licence of one source in a list file, for the check before it's sent.</summary>
public sealed record ImportLicence(ImportLicenceState State, string Text);

/// <summary>What the check found out about one source. Nothing is written.</summary>
public sealed record ImportSourceCheck(string? Missing, ImportLicence Licence);

/// <summary>
/// Looks up a listed source's licence: first a pack in the user's libraries (its licence was confirmed when it was imported), then a
/// licence file next to the listed files in the archive. A found file is named and searched for restrictions, never summarised, and
/// never counts as confirmed.
/// </summary>
public static class ImportLicences
{
    public static ImportSourceCheck Check(ImportListSource s, string archiveRoot, IReadOnlyList<(LibraryPaths Paths, Catalogue Cat)> libraries,
        Dictionary<string, IReadOnlyList<TextFile>>? cache = null)
    {
        var missing = Missing(s, archiveRoot);
        if (FromLibrary(s, libraries) is { } known) return new(missing, known);
        if (missing != null) return new(missing, None);
        try { return new(null, FromFiles(s, archiveRoot, cache ?? new(StringComparer.OrdinalIgnoreCase)) ?? None); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or SharpCompressException or InvalidOperationException
                                      or NotSupportedException or System.Security.Cryptography.CryptographicException or ArgumentException or IndexOutOfRangeException)
        { return new($"Can't read {s.Chain.FirstOrDefault() ?? s.Name}: {e.Message}", None); }
    }

    private static readonly ImportLicence None = new(ImportLicenceState.NotConfirmed, "No licence found. Check the terms where you got it.");

    private static string? Missing(ImportListSource s, string root)
    {
        if (!s.IsLoose) return ProjectImporter.UnderRoot(root, s.Chain[0]) is { } f && File.Exists(f) ? null : $"Can't find {s.Chain[0]} in the archive folder.";
        int gone = s.Files.Count(x => ProjectImporter.UnderRoot(root, x.Path) is not { } f || !File.Exists(f));
        return gone == 0 ? null : $"{gone:N0} of its {s.Files.Count:N0} loose file(s) aren't in the archive folder.";
    }

    private static ImportLicence? FromLibrary(ImportListSource s, IReadOnlyList<(LibraryPaths Paths, Catalogue Cat)> libraries)
    {
        var fileNames = s.Chain.Select(c => c.Split('/')[^1]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var name = ProjectImportList.Norm(s.Name);
        ImportLicence? restricted = null, fine = null;
        foreach (var (paths, cat) in libraries)
        {
            var packs = cat.Imported.Where(p => fileNames.Contains(p.SourceName))
                .Select(p => new PackInfo { Name = p.Name, Licence = p.Licence, LicenceFile = p.LicenceFile })
                .Concat(cat.Packs.Where(p => name.Length > 0 && ProjectImportList.Norm(p.Name) == name));
            foreach (var p in packs)
            {
                if (string.IsNullOrWhiteSpace(p.Licence) || p.Licence.Equals("Unknown", StringComparison.OrdinalIgnoreCase)) continue;
                if (ProjectAvailability.Warning(paths.Root, p) is { } w) restricted ??= new(ImportLicenceState.Restricted, $"{p.Licence} (from \"{p.Name}\" in your library). {w}");
                else fine ??= new(ImportLicenceState.Known, $"{p.Licence} (from \"{p.Name}\" in your library)");
            }
        }
        return restricted ?? fine;
    }

    /// <summary>A licence or readme file, with its text when it's a small plain text file that can be read quickly.</summary>
    public sealed record TextFile(string Path, string? Text);

    private static ImportLicence? FromFiles(ImportListSource s, string root, Dictionary<string, IReadOnlyList<TextFile>> cache)
    {
        // Only files in a folder the listed files are in (or above): an archive of many packs has a licence per pack.
        var inside = s.IsLoose || s.Chain.Count == 1 && !s.IsUnityPackage ? s.Files.Select(f => f.Path) : s.Chain.Skip(1).Take(1);
        var folders = inside.SelectMany(Above).ToHashSet(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<TextFile> files;
        if (s.IsLoose)
            files = folders.Where(f => f.Length > 0).SelectMany(f => ProjectImporter.UnderRoot(root, f) is { } dir && Directory.Exists(dir)
                ? Directory.EnumerateFiles(dir).Where(x => Interesting(x, new FileInfo(x).Length))
                    .Select(x => new TextFile(f + "/" + Path.GetFileName(x), Readable(x, new FileInfo(x).Length) ? File.ReadAllText(x) : null))
                : Enumerable.Empty<TextFile>()).ToList();
        else
        {
            if (Path.GetExtension(s.Chain[0]).Equals(".unitypackage", StringComparison.OrdinalIgnoreCase)) return null; // nothing beside the package
            if (!cache.TryGetValue(s.Chain[0], out var listed)) cache[s.Chain[0]] = listed = InArchive(ProjectImporter.UnderRoot(root, s.Chain[0])!);
            files = listed;
        }
        var near = files.Where(f => folders.Contains(Folder(f.Path))).OrderBy(f => ReadmeScanner.Priority(f.Path)).ToList();
        foreach (var f in near)
            if (ReadmeScanner.RestrictionIn(f.Text) is { } w) return new(ImportLicenceState.Restricted, $"{w} (found in {f.Path})");
        var lic = near.FirstOrDefault(f => LicenceStore.IsLicenceName(Path.GetFileName(f.Path)));
        return lic == null ? null : new(ImportLicenceState.NotConfirmed, $"Not confirmed. It came with a licence file: {lic.Path}. Read it before you use this.");
    }

    private static bool Interesting(string path, long size) => LicenceStore.IsLicenceName(Path.GetFileName(path)) || Readable(path, size) && ReadmeScanner.Priority(path) < 3;
    private static bool Readable(string path, long size) => ReadmeScanner.IsCandidate(path, size);

    private static List<TextFile> InArchive(string file)
    {
        using var archive = ArchiveFactory.OpenArchive(file);
        // Reading one file out of a solid archive means unpacking everything before it: there, only names are used.
        bool quick = !archive.IsSolid && archive.Type != ArchiveType.SevenZip;
        var list = new List<TextFile>();
        foreach (var e in archive.Entries)
        {
            if (e.IsDirectory || e.Key == null) continue;
            var key = e.Key.Replace('\\', '/');
            if (!Interesting(key, e.Size)) continue;
            string? text = null;
            if (quick && Readable(key, e.Size)) { using var sr = new StreamReader(e.OpenEntryStream()); text = sr.ReadToEnd(); }
            list.Add(new TextFile(key, text));
        }
        return list;
    }

    private static string Folder(string path) => path.LastIndexOf('/') is var i and >= 0 ? path[..i] : "";

    private static IEnumerable<string> Above(string path)
    {
        for (var f = Folder(path); ; f = Folder(f)) { yield return f; if (f.Length == 0) yield break; }
    }
}
