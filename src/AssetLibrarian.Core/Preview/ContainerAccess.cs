using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Scanning;
using SharpCompress.Archives;
using AssetLibrarian.Core.Organising;

namespace AssetLibrarian.Core.Preview;

/// <summary>Gives a real file path for any asset, pulling entries out of .unitypackage/zip files into a temp cache.</summary>
public static class ContainerAccess
{
    public static string? LocalFile(AssetRecord a, LibraryPaths paths)
    {
        if (!a.IsInContainer) return paths.Full(a.Path);
        var container = paths.Full(a.Path);
        if (!File.Exists(container)) return null;

        if (a.UnityGuid != null)
            return UnityPackageReader.ExtractToTemp(container, a.UnityGuid, a.Extension, paths.TempDir);

        // An .obj finds its colours and textures through the .mtl files beside it, so those come out with it.
        if (a.Extension.Equals(".obj", StringComparison.OrdinalIgnoreCase) && a.InnerPath is { } inner)
            return ObjWithMaterials(container, inner, Path.Combine(paths.TempDir, "obj-preview",
                Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes($"{a.Path}|{new FileInfo(container).LastWriteTimeUtc.Ticks}")))[..16]));

        Directory.CreateDirectory(paths.TempDir);
        var key = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(a.Id)))[..16];
        var target = Path.Combine(paths.TempDir, key + a.Extension);
        if (File.Exists(target)) return target;
        using var archive = ArchiveFactory.OpenArchive(container);
        var entry = archive.Entries.FirstOrDefault(e => !e.IsDirectory && e.Key?.Replace('\\', '/') == a.InnerPath);
        if (entry == null) return null;
        using (var src = entry.OpenEntryStream())
        using (var dst = File.Create(target))
            src.CopyTo(dst);
        return target;
    }

    private static string? ObjWithMaterials(string container, string inner, string tempDir)
    {
        static string Folder(string p) => p.LastIndexOf('/') is var i && i < 0 ? "" : p[..i];
        var want = ArchiveContents(container).Select(e => e.Path)
            .Where(p => p == inner || p.EndsWith(".mtl", StringComparison.OrdinalIgnoreCase) && Folder(p).Equals(Folder(inner), StringComparison.OrdinalIgnoreCase))
            .ToList();
        return ExtractArchiveToTemp(container, want, tempDir).GetValueOrDefault(inner);
    }

    /// <summary>True for an archive entry that's Mac or Windows clutter (__MACOSX folder, ._ files, .DS_Store, Thumbs.db, Unity .meta sidecars).</summary>
    public static bool IsJunkEntry(string path)
    {
        var p = path.Replace('\\', '/');
        return p.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase) || p.Contains("/__MACOSX/", StringComparison.OrdinalIgnoreCase)
               || Classifier.IsIgnored(Path.GetFileName(p));
    }

    /// <summary>What's in a zip, rar or 7z: each file's path (also its id) and size. Folders and clutter are left out.</summary>
    public static List<(string Id, string Path, long Size)> ArchiveContents(string archivePath, CancellationToken ct = default)
    {
        using var archive = ArchiveFactory.OpenArchive(archivePath);
        var list = new List<(string, string, long)>();
        foreach (var e in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (e.IsDirectory || string.IsNullOrEmpty(e.Key)) continue;
            var key = e.Key.Replace('\\', '/');
            if (IsJunkEntry(key)) continue;
            list.Add((key, key, e.Size));
        }
        return list.OrderBy(x => x.Item2, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Pulls several archive entries into the temp folder (for previews), keeping their folders so an .obj still finds
    /// its .mtl. Entry path → file on disk; missing ones are left out. Only reads the archive.
    /// </summary>
    public static Dictionary<string, string> ExtractArchiveToTemp(string archivePath, IReadOnlyCollection<string> entryPaths, string tempDir, CancellationToken ct = default)
    {
        var done = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var want = new HashSet<string>(entryPaths, StringComparer.OrdinalIgnoreCase);
        string Target(string key) => Path.Combine(new[] { tempDir }.Concat(key.Split('/')
            .Where(seg => seg.Length > 0 && seg != "." && seg != "..").Select(OrganisePlanner.Safe)).ToArray());
        foreach (var k in want) { var t = Target(k); if (File.Exists(t)) done[k] = t; }
        if (done.Count == want.Count) return done;
        using var archive = ArchiveFactory.OpenArchive(archivePath);
        foreach (var e in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (e.IsDirectory || e.Key == null) continue;
            var key = e.Key.Replace('\\', '/');
            if (!want.Contains(key) || done.ContainsKey(key)) continue;
            var target = Target(key);
            if (!Path.GetFullPath(target).StartsWith(Path.GetFullPath(tempDir), StringComparison.OrdinalIgnoreCase)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using (var src = e.OpenEntryStream())
            using (var dst = File.Create(target))
                src.CopyTo(dst);
            done[key] = target;
        }
        return done;
    }

    /// <summary>Clears preview files pulled out of packages.</summary>
    public static void ClearTemp(LibraryPaths paths)
    {
        if (!Directory.Exists(paths.TempDir)) return;
        foreach (var f in Directory.EnumerateFiles(paths.TempDir)) { try { File.Delete(f); } catch (IOException) { } }
    }
}
