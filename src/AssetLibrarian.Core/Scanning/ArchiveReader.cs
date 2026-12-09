using SharpCompress.Archives;

namespace AssetLibrarian.Core.Scanning;

public sealed class ArchiveEntryInfo
{
    public string Path = "";
    public long Size;
    public uint? Crc;
    public DateTime? Modified;
}

/// <summary>Lists and extracts .zip, .rar and .7z files.</summary>
public static class ArchiveReader
{
    public static List<ArchiveEntryInfo> List(string archivePath)
    {
        if (Import.LooseFiles.IsLoose(archivePath))
            return Import.LooseFiles.Map(archivePath).Select(kv => new ArchiveEntryInfo
            {
                Path = kv.Key, Size = new FileInfo(kv.Value).Length, Modified = File.GetLastWriteTime(kv.Value),
            }).ToList();
        using var archive = ArchiveFactory.OpenArchive(archivePath);
        return archive.Entries
            .Where(e => !e.IsDirectory && e.Key != null)
            .Select(e => new ArchiveEntryInfo
            {
                Path = e.Key!.Replace('\\', '/'),
                Size = e.Size,
                Crc = e.Crc == 0 ? null : (uint)e.Crc,
                Modified = e.LastModifiedTime,
            })
            .ToList();
    }

    /// <summary>
    /// Extracts everything into <paramref name="targetDir"/>. If the archive has a single top-level folder it's
    /// skipped so you don't get Pack/Pack/... nesting. Never overwrites: an existing file makes the whole
    /// extraction stop before anything is written.
    /// </summary>
    public static List<string> ExtractAll(string archivePath, string targetDir, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        using var archive = ArchiveFactory.OpenArchive(archivePath);
        var files = archive.Entries.Where(e => !e.IsDirectory && e.Key != null).ToList();
        var paths = files.Select(e => e.Key!.Replace('\\', '/').TrimStart('/')).ToList();
        string strip = CommonTopFolder(paths);

        var fullTarget = System.IO.Path.GetFullPath(targetDir);
        var plan = new List<(IArchiveEntry Entry, string Dest)>();
        for (int i = 0; i < files.Count; i++)
        {
            if (paths[i].StartsWith("__MACOSX/", StringComparison.Ordinal)) continue; // Mac zip junk
            var rel = paths[i][strip.Length..];
            if (rel.Length == 0) continue;
            var dest = System.IO.Path.GetFullPath(System.IO.Path.Combine(fullTarget, rel));
            if (!AssetLibrarian.Core.Model.PathSafety.IsInside(dest, fullTarget))
                throw new InvalidOperationException($"Archive entry tries to write outside the target folder: {rel}");
            if (File.Exists(dest)) throw new IOException($"Would overwrite an existing file, stopping: {dest}");
            plan.Add((files[i], dest));
        }

        var written = new List<string>();
        foreach (var (entry, dest) in plan)
        {
            ct.ThrowIfCancellationRequested();
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dest)!);
            using (var src = entry.OpenEntryStream())
            using (var outFs = File.Create(dest))
                src.CopyTo(outFs);
            if (entry.LastModifiedTime is { } t) File.SetLastWriteTime(dest, t);
            written.Add(dest);
            progress?.Report(dest);
        }
        return written;
    }

    internal static string CommonTopFolder(IReadOnlyList<string> paths)
    {
        var real = paths.Where(p => !p.StartsWith("__MACOSX/", StringComparison.Ordinal)).ToList();
        if (real.Count == 0) return "";
        var firstSlash = real[0].IndexOf('/');
        if (firstSlash <= 0) return "";
        var top = real[0][..(firstSlash + 1)];
        return real.All(p => p.StartsWith(top, StringComparison.Ordinal)) ? top : "";
    }
}
