using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using AssetLibrarian.Core.Scanning;

namespace AssetLibrarian.Core.Scanning;

/// <summary>One asset inside a .unitypackage.</summary>
public sealed class UnityPackageEntry
{
    public string Guid = "";
    public string? PathName;          // e.g. "Assets/PolygonChristmas/Models/SM_Tree.fbx"
    public long Size;
    public bool HasAsset;             // folders have only a .meta
    public ContentInfo? Content;
    public List<string>? MetaGuids;   // GUIDs referenced by the .meta (e.g. FBX material remaps)
}

/// <summary>
/// Reads .unitypackage files. They are gzipped tar archives with one folder per asset GUID holding
/// "pathname" (the asset's path in the project), "asset" (the bytes) and "asset.meta" (Unity's import settings).
/// No Unity install is needed to read them.
/// </summary>
public static class UnityPackageReader
{
    public static List<UnityPackageEntry> List(string packagePath, CancellationToken ct = default)
    {
        var entries = new Dictionary<string, UnityPackageEntry>(StringComparer.OrdinalIgnoreCase);
        using var fs = new FileStream(packagePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
        using var gz = new GZipStream(fs, CompressionMode.Decompress);
        using var tar = new TarReader(gz);

        TarEntry? te;
        while ((te = tar.GetNextEntry()) != null)
        {
            ct.ThrowIfCancellationRequested();
            if (te.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)) continue;
            var (guid, part) = Split(te.Name);
            if (guid == null) continue;
            if (!entries.TryGetValue(guid, out var e)) entries[guid] = e = new UnityPackageEntry { Guid = guid };

            switch (part)
            {
                case "pathname":
                    using (var sr = new StreamReader(te.DataStream!, Encoding.UTF8))
                        e.PathName = sr.ReadLine()?.Trim().Replace('\\', '/');
                    break;
                case "asset":
                    e.HasAsset = true;
                    e.Size = te.Length;
                    // The real extension isn't known until "pathname" is read (tar order isn't fixed), so sniff the bytes.
                    e.Content = ContentInspector.Inspect(te.DataStream!, ".any", computeHash: true);
                    break;
                case "asset.meta":
                    var meta = ContentInspector.Inspect(te.DataStream!, ".meta", computeHash: false);
                    e.MetaGuids = meta.Guids;
                    break;
            }
        }
        return entries.Values.Where(e => e.PathName != null).ToList();
    }

    /// <summary>Just the asset paths in a package (no hashing), for quick checks.</summary>
    public static List<string> PathNames(string packagePath, CancellationToken ct = default)
    {
        var names = new List<string>();
        ForEachEntry(packagePath, (_, part, data) =>
        {
            if (part != "pathname") return;
            using var sr = new StreamReader(data, Encoding.UTF8);
            if (sr.ReadLine()?.Trim().Replace('\\', '/') is { Length: > 0 } p) names.Add(p);
        }, ct);
        return names;
    }

    private static (string? guid, string part) Split(string name)
    {
        var n = name.Replace('\\', '/');
        if (n.StartsWith("./")) n = n[2..];
        var slash = n.IndexOf('/');
        if (slash != 32) return (null, "");
        return (n[..32], n[(slash + 1)..]);
    }

    /// <summary>Extracts the given GUIDs' assets and .meta files into <paramref name="projectRoot"/> at their package paths
    /// (optionally re-rooted). Existing files are never overwritten; they're returned as skipped.</summary>
    public static ExtractResult Extract(string packagePath, IReadOnlySet<string> guids, string projectRoot,
        Func<string, string>? remapPath = null, CancellationToken ct = default)
    {
        var result = new ExtractResult();
        // Pass 1: pathnames (tar order isn't guaranteed, so we need them before writing).
        var pathNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        ForEachEntry(packagePath, (guid, part, data) =>
        {
            if (part == "pathname" && guids.Contains(guid))
            {
                using var sr = new StreamReader(data, Encoding.UTF8);
                var p = sr.ReadLine()?.Trim().Replace('\\', '/');
                if (p != null) pathNames[guid] = remapPath?.Invoke(p) ?? p;
            }
        }, ct);

        // Pass 2: write files.
        ForEachEntry(packagePath, (guid, part, data) =>
        {
            if (!pathNames.TryGetValue(guid, out var rel)) return;
            string? target = part switch
            {
                "asset" => rel,
                "asset.meta" => rel + ".meta",
                _ => null,
            };
            if (target == null) return;
            var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(projectRoot, target));
            if (!target.StartsWith("Assets/", StringComparison.Ordinal) || target.Contains("/../") || target.Contains("\\")
                || !AssetLibrarian.Core.Model.PathSafety.IsInside(full, System.IO.Path.Combine(projectRoot, "Assets")))
                throw new InvalidOperationException($"Package path escapes the project: {target}");
            if (File.Exists(full)) { result.Skipped.Add(target); return; }
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
            using (var outFs = File.Create(full)) data.CopyTo(outFs);
            result.Written.Add(target);
        }, ct);
        return result;
    }

    /// <summary>
    /// Extracts assets as plain files (no .meta) to the paths given for each GUID, relative to <paramref name="root"/>
    /// (for apps other than Unity). Existing files are never overwritten; they're returned as skipped.
    /// </summary>
    public static ExtractResult ExtractPlain(string packagePath, IReadOnlyDictionary<string, string> guidToRel, string root, CancellationToken ct = default)
    {
        var result = new ExtractResult();
        var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ForEachEntry(packagePath, (guid, part, data) =>
        {
            if (part != "asset" || !guidToRel.TryGetValue(guid, out var rel) || !done.Add(guid)) return;
            var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, rel));
            if (!AssetLibrarian.Core.Model.PathSafety.IsInside(full, root)) throw new InvalidOperationException($"Path escapes the project: {rel}");
            if (File.Exists(full)) { result.Skipped.Add(rel); return; }
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
            using (var outFs = new FileStream(full, FileMode.CreateNew)) data.CopyTo(outFs);
            result.Written.Add(rel);
        }, ct);
        return result;
    }

    /// <summary>Extracts one asset's bytes to a temp file (for previews). Returns null if not found.</summary>
    public static string? ExtractToTemp(string packagePath, string guid, string extension, string tempDir)
    {
        Directory.CreateDirectory(tempDir);
        var target = System.IO.Path.Combine(tempDir, guid + extension);
        if (File.Exists(target)) return target;
        bool found = false;
        ForEachEntry(packagePath, (g, part, data) =>
        {
            if (found || part != "asset" || !g.Equals(guid, StringComparison.OrdinalIgnoreCase)) return;
            using var outFs = File.Create(target);
            data.CopyTo(outFs);
            found = true;
        }, default);
        return found ? target : null;
    }

    /// <summary>What's in a package, quickly: each asset's GUID, path and size (no hashing, folders left out).</summary>
    public static List<(string Guid, string Path, long Size)> Contents(string packagePath, CancellationToken ct = default)
    {
        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        ForEachEntry(packagePath, (guid, part, data) =>
        {
            if (part == "pathname")
            {
                using var sr = new StreamReader(data, Encoding.UTF8);
                if (sr.ReadLine()?.Trim().Replace('\\', '/') is { Length: > 0 } p) paths[guid] = p;
            }
            else if (part == "asset") sizes[guid] = data.CanSeek ? data.Length : CountBytes(data);
        }, ct);
        return paths.Where(kv => sizes.ContainsKey(kv.Key)).Select(kv => (kv.Key, kv.Value, sizes[kv.Key]))
            .OrderBy(x => x.Value, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static long CountBytes(Stream s)
    {
        var buf = new byte[81920]; long n = 0; int r;
        while ((r = s.Read(buf, 0, buf.Length)) > 0) n += r;
        return n;
    }

    /// <summary>Extracts several assets to temp files in one pass (for previews): GUID → file. Missing ones are left out.</summary>
    public static Dictionary<string, string> ExtractManyToTemp(string packagePath, IReadOnlyDictionary<string, string> guidToExtension, string tempDir,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(tempDir);
        var done = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (g, ext) in guidToExtension)
        {
            var t = System.IO.Path.Combine(tempDir, g + ext);
            if (File.Exists(t)) done[g] = t;
        }
        if (done.Count == guidToExtension.Count) return done;
        ForEachEntry(packagePath, (g, part, data) =>
        {
            if (part != "asset" || done.ContainsKey(g) || !guidToExtension.TryGetValue(g, out var ext)) return;
            var target = System.IO.Path.Combine(tempDir, g + ext);
            using (var outFs = File.Create(target)) data.CopyTo(outFs);
            done[g] = target;
        }, ct);
        return done;
    }

    private static void ForEachEntry(string packagePath, Action<string, string, Stream> visit, CancellationToken ct)
    {
        using var fs = new FileStream(packagePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
        using var gz = new GZipStream(fs, CompressionMode.Decompress);
        using var tar = new TarReader(gz);
        TarEntry? te;
        while ((te = tar.GetNextEntry()) != null)
        {
            ct.ThrowIfCancellationRequested();
            if (te.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) || te.DataStream == null) continue;
            var (guid, part) = Split(te.Name);
            if (guid == null) continue;
            visit(guid, part, te.DataStream);
        }
    }
}

public sealed class ExtractResult
{
    public List<string> Written { get; } = new();
    public List<string> Skipped { get; } = new();
}
