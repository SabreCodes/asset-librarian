using System.IO.Hashing;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Scanning;

namespace AssetLibrarian.Core.Organising;

public sealed class DuplicateGroup
{
    public string Key = "";
    public long Size;
    public List<AssetRecord> Members = new();
    /// <summary>Bytes on disk that could be freed by keeping one loose copy.</summary>
    public long WastedBytes => Size * Math.Max(0, Members.Count(m => !m.IsInContainer) - 1);
}

public sealed class PackOverlap
{
    public PackInfo A = null!, B = null!;
    public int SharedFiles;
    public int OnlyInA, OnlyInB;
    public string Recommendation = "";
}

public sealed class SharedPackageContent
{
    public string InnerFolder = "";
    public int Files;
    public long Bytes;
    public List<string> Packages = new();
}

/// <summary>Finds identical files, overlapping packs (source files vs .unitypackage) and content repeated across packages.</summary>
public static class DuplicateFinder
{
    /// <summary>
    /// Exact duplicates by content. Loose files are compared size → quick hash → full hash, so only files that
    /// really might match get read in full. Loose files are also matched against .unitypackage entries (by SHA-256)
    /// and zip entries (by CRC32).
    /// </summary>
    public static List<DuplicateGroup> FindExact(Catalogue cat, LibraryPaths paths, IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
    {
        var loose = cat.Assets.Where(a => !a.IsInContainer && a.Size > 0).ToList();
        var inPackages = cat.Assets.Where(a => a.IsInContainer && a.FullHash != null && a.Size > 0).ToList();
        var inZips = cat.Assets.Where(a => a.IsInContainer && a.FullHash == null && a.Crc32 != null && a.Size > 0).ToList();

        var packageSizes = inPackages.Select(a => a.Size).ToHashSet();
        var zipSizes = inZips.Select(a => a.Size).ToHashSet();

        // Which loose files are worth hashing: same size as another loose file or as a container entry.
        var sizeCounts = loose.GroupBy(a => a.Size).ToDictionary(g => g.Key, g => g.Count());
        var candidates = loose.Where(a => sizeCounts[a.Size] > 1 || packageSizes.Contains(a.Size) || zipSizes.Contains(a.Size)).ToList();

        int done = 0;
        foreach (var a in candidates)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new ScanProgress("Checking for duplicates", ++done, candidates.Count, a.Path));
            var full = paths.Full(a.Path);
            if (!File.Exists(full)) continue;
            try
            {
                a.QuickHash ??= ContentInspector.QuickHash(full);
                if (zipSizes.Contains(a.Size) && a.Crc32 == null)
                {
                    using var fs = File.OpenRead(full);
                    var crc = new Crc32();
                    crc.Append(fs);
                    a.Crc32 = crc.GetCurrentHashAsUInt32();
                }
            }
            catch (IOException) { }
        }

        // Full hash for loose files whose quick hash collides, or that might match a package entry.
        foreach (var g in candidates.Where(a => a.QuickHash != null).GroupBy(a => a.QuickHash))
        {
            bool needFull = g.Count() > 1 || packageSizes.Contains(g.First().Size);
            if (!needFull) continue;
            foreach (var a in g)
            {
                ct.ThrowIfCancellationRequested();
                try { a.FullHash ??= ContentInspector.FullHash(paths.Full(a.Path)); } catch (IOException) { }
            }
        }

        return GroupKnown(cat);
    }

    /// <summary>Groups duplicates using only hashes already stored in the catalogue (reads no files, so it's instant).
    /// Complete after <see cref="FindExact"/> has run once; used by the catalogue sync.</summary>
    public static List<DuplicateGroup> GroupKnown(Catalogue cat)
    {
        var groups = new List<DuplicateGroup>();
        foreach (var g in cat.Assets.Where(a => a.FullHash != null && a.Size > 0).GroupBy(a => a.FullHash))
        {
            var members = g.ToList();
            if (members.Count < 2) continue;
            // Two copies inside the same package isn't something you can act on.
            if (members.All(m => m.IsInContainer) && members.Select(m => m.Path).Distinct().Count() < 2) continue;
            groups.Add(new DuplicateGroup { Key = "sha256:" + g.Key, Size = members[0].Size, Members = members });
        }
        foreach (var g in cat.Assets.Where(a => a.Crc32 != null && a.Size > 0).GroupBy(a => (a.Size, a.Crc32)))
        {
            var members = g.ToList();
            if (members.Count < 2 || !members.Any(m => m.IsInContainer && m.FullHash == null)) continue; // only zip matches here
            groups.Add(new DuplicateGroup { Key = $"crc32:{g.Key.Crc32:x8}:{g.Key.Size}", Size = g.Key.Size, Members = members });
        }
        return groups.OrderByDescending(g => g.WastedBytes).ThenByDescending(g => g.Size).ToList();
    }

    /// <summary>
    /// Packs that contain largely the same files, matched by file name (models, textures, audio). This is how
    /// "X_SourceFiles.zip" gets paired with "X_Unity.unitypackage", even when their names differ.
    /// </summary>
    public static List<PackOverlap> FindPackOverlaps(Catalogue cat)
    {
        static bool Counts(AssetRecord a) => a.Kind is AssetKind.Model or AssetKind.Texture or AssetKind.Audio or AssetKind.Animation;
        var packs = cat.PackIndex();
        var namesByPack = cat.Assets.Where(Counts)
            .GroupBy(a => a.PackKey, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(a => a.Name.ToLowerInvariant()).ToHashSet(), StringComparer.OrdinalIgnoreCase);

        // Shared content repeated in many packages (e.g. Synty's PolygonGeneric) would pair everything with
        // everything, so names that appear in 3+ packs are left out of pairing.
        var nameFreq = namesByPack.SelectMany(kv => kv.Value).GroupBy(n => n).ToDictionary(g => g.Key, g => g.Count());
        var index = new Dictionary<string, List<string>>();
        foreach (var (pack, names) in namesByPack)
            foreach (var n in names.Where(n => nameFreq[n] <= 2))
                (index.TryGetValue(n, out var l) ? l : index[n] = new()).Add(pack);

        var pairCounts = new Dictionary<(string, string), int>();
        foreach (var list in index.Values.Where(l => l.Count == 2))
        {
            var key = string.CompareOrdinal(list[0], list[1]) < 0 ? (list[0], list[1]) : (list[1], list[0]);
            pairCounts[key] = pairCounts.GetValueOrDefault(key) + 1;
        }

        var result = new List<PackOverlap>();
        foreach (var ((ka, kb), shared) in pairCounts)
        {
            var na = namesByPack[ka].Where(n => nameFreq[n] <= 2).ToHashSet();
            var nb = namesByPack[kb].Where(n => nameFreq[n] <= 2).ToHashSet();
            int smaller = Math.Min(na.Count, nb.Count);
            if (smaller == 0 || shared < Math.Max(1, smaller * 0.5)) continue;
            if (!packs.TryGetValue(ka, out var pa) || !packs.TryGetValue(kb, out var pb)) continue;
            var o = new PackOverlap { A = pa, B = pb, SharedFiles = shared, OnlyInA = na.Count - shared, OnlyInB = nb.Count - shared };
            o.Recommendation = Recommend(cat, o);
            result.Add(o);
        }
        return result.OrderBy(o => o.A.Name).ToList();
    }

    private static string Recommend(Catalogue cat, PackOverlap o)
    {
        var (pkg, src) = o.A.SourceType == "UnityPackage" && o.B.SourceType != "UnityPackage" ? (o.A, o.B)
                       : o.B.SourceType == "UnityPackage" && o.A.SourceType != "UnityPackage" ? (o.B, o.A)
                       : (null, null);
        if (pkg == null || src == null)
            return $"Both hold {o.SharedFiles} of the same files. Keep the newer or more complete one.";

        int prefabs = cat.Assets.Count(a => a.PackKey == pkg.Key && a.Kind == AssetKind.Prefab);
        int mats = cat.Assets.Count(a => a.PackKey == pkg.Key && a.Kind == AssetKind.Material);
        int onlyInSrc = ReferenceEquals(src, o.A) ? o.OnlyInA : o.OnlyInB;
        var text = $"For Unity, keep \"{pkg.Name}\" (.unitypackage): it has {prefabs} prefabs and {mats} materials ready to use. " +
                   $"\"{src.Name}\" is the raw source ({o.SharedFiles} matching files), only needed to edit models in Blender";
        return onlyInSrc > 0 ? text + $", and it has {onlyInSrc} files the package doesn't." : text + ".";
    }

    /// <summary>Folders inside .unitypackages that appear (same GUIDs) in more than one package, e.g. Synty's shared PolygonGeneric content.</summary>
    public static List<SharedPackageContent> FindSharedPackageContent(Catalogue cat)
    {
        var entries = cat.Assets.Where(a => a.UnityGuid != null).ToList();
        var guidPackages = entries.GroupBy(a => a.UnityGuid!).Where(g => g.Select(a => a.Path).Distinct().Count() > 1).ToList();
        return guidPackages
            .SelectMany(g => g)
            .GroupBy(a => Folder(a.InnerPath!))
            .Select(g => new SharedPackageContent
            {
                InnerFolder = g.Key,
                Files = g.Select(a => a.UnityGuid).Distinct().Count(),
                Bytes = g.GroupBy(a => a.UnityGuid).Sum(x => x.First().Size),
                Packages = g.Select(a => a.Path).Distinct().OrderBy(p => p).ToList(),
            })
            .Where(s => s.Files >= 5)
            .OrderByDescending(s => s.Bytes)
            .ToList();

        static string Folder(string inner)
        {
            var segs = inner.Split('/');
            return string.Join('/', segs.Take(Math.Min(3, segs.Length - 1)));
        }
    }
}
