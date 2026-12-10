using System.Text;
using AssetLibrarian.Core.Model;

namespace AssetLibrarian.Core.Scanning;

public sealed record ScanProgress(string Stage, int Done, int Total, string? Current);

public sealed class ScanOptions
{
    /// <summary>List the contents of .unitypackage files (reads each package fully once; cached afterwards).</summary>
    public bool ReadUnityPackages { get; set; } = true;
    /// <summary>List the contents of zip/rar/7z files (only reads their index, which is quick).</summary>
    public bool ReadArchives { get; set; } = true;
}

/// <summary>
/// Walks the library folder and builds the catalogue. Rescans are incremental: a file whose path, size and
/// modified time haven't changed keeps its existing record, so only new or changed files are read.
/// </summary>
public sealed class Scanner
{
    private readonly string _root;
    private readonly ScanOptions _options;

    public Scanner(string libraryRoot, ScanOptions? options = null)
    {
        _root = System.IO.Path.GetFullPath(libraryRoot);
        _options = options ?? new ScanOptions();
    }

    public Catalogue Scan(Catalogue? previous, IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
    {
        var old = (previous?.Assets ?? new()).GroupBy(a => a.Path, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var oldPacks = previous?.PackIndex() ?? new(StringComparer.OrdinalIgnoreCase);

        progress?.Report(new ScanProgress("Finding files", 0, 0, _root));
        var files = EnumerateFiles().ToList();

        var assets = new List<AssetRecord>(files.Count);
        int done = 0;
        foreach (var fi in files)
        {
            ct.ThrowIfCancellationRequested();
            var rel = Rel(fi.FullName);
            progress?.Report(new ScanProgress("Reading", ++done, files.Count, rel));

            if (old.TryGetValue(rel, out var prior) && prior.FirstOrDefault(a => !a.IsInContainer) is { } same
                && same.Size == fi.Length && Math.Abs((same.Modified - fi.LastWriteTimeUtc).TotalMilliseconds) < 1)
            {
                // Unchanged: keep everything we learned last time, including container contents.
                foreach (var a in prior) a.PackKey = PackDetector.PackKeyFor(a.Path);
                assets.AddRange(prior);
                continue;
            }

            try
            {
                // Materialise first: if a corrupt zip/package throws halfway, nothing partial is kept.
                assets.AddRange(ReadFile(fi, rel, ct).ToList());
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Corrupt, locked or unreadable file: one bad file must not stop the scan. Record it, tagged.
                assets.Add(new AssetRecord
                {
                    Id = rel, Path = rel, Name = fi.Name, Extension = fi.Extension.ToLowerInvariant(),
                    Kind = Classifier.Classify(rel), Size = fi.Length, Modified = fi.LastWriteTimeUtc,
                    PackKey = PackDetector.PackKeyFor(rel), Tags = { "unreadable: " + ex.Message },
                });
            }
        }

        // Tags you gave a file survive it being re-read (e.g. after it changed on disk).
        // So do smart tags you removed, even from a file left with no tags, so they aren't suggested again.
        foreach (var a in assets)
            if (a.Tags.Count == 0 && old.TryGetValue(a.Path, out var was) && was.FirstOrDefault(o => o.Id == a.Id) is { } w && !ReferenceEquals(w, a)
                && (w.Tags.Count > 0 || w.RejectedSmartTags is { Count: > 0 }))
            {
                a.Tags = w.Tags; a.SmartTags = w.SmartTags; a.RejectedSmartTags = w.RejectedSmartTags;
            }
        var cat = new Catalogue
        {
            LibraryRoot = _root, LastScanUtc = DateTime.UtcNow, Assets = assets,
            Groups = previous?.Groups ?? new(), Imported = previous?.Imported ?? new(), LicenceLinks = previous?.LicenceLinks ?? new(),
        };
        // Files that arrived through the import review get the tags chosen there (only the first time they're seen).
        var importTags = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var ip in cat.Imported.Where(i => i.Tags.Count > 0))
            foreach (var f in ip.Files) importTags.TryAdd(f, ip.Tags);
        foreach (var a in assets)
            if (a.Tags.Count == 0 && !a.IsInContainer && !old.ContainsKey(a.Path) && importTags.TryGetValue(a.Path, out var t))
                a.Tags = t.ToList();
        progress?.Report(new ScanProgress("Working out packs", 0, 0, null));
        PackDetector.JoinPacks(assets, cat.Imported);
        cat.Packs = BuildPacks(assets, oldPacks);
        SourceFiles.MarkSourcePacks(cat);
        ApplyLicenceLinks(cat);
        ApplyOrigins(cat);
        return cat;
    }

    /// <summary>
    /// A pack covered by a licence in _Licenses shows that licence (and vendor) and points at the file.
    /// Packs you edited by hand keep your licence text but still get the file link.
    /// </summary>
    public static void ApplyLicenceLinks(Catalogue cat)
    {
        if (cat.LicenceLinks.Count == 0) return;
        var byMember = new Dictionary<string, LicenceLink>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in cat.LicenceLinks) foreach (var m in l.Members) byMember[m] = l;
        foreach (var grp in cat.Assets.GroupBy(a => a.PackKey, StringComparer.OrdinalIgnoreCase))
        {
            var link = grp.Select(a => byMember.GetValueOrDefault(a.Path)).FirstOrDefault(l => l != null);
            if (link == null) continue;
            var p = cat.Packs.FirstOrDefault(x => x.Key.Equals(grp.Key, StringComparison.OrdinalIgnoreCase));
            if (p == null) continue;
            p.LicenceFile = link.File;
            if (p.UserEdited) continue;
            p.Licence = link.Label;
            if (!string.IsNullOrWhiteSpace(link.Vendor)) p.Vendor = link.Vendor!;
        }
    }

    /// <summary>Packs that came through the import review show where they came from (e.g. "OpenGameArt").</summary>
    public static void ApplyOrigins(Catalogue cat)
    {
        var byFile = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ip in cat.Imported.Where(i => !string.IsNullOrWhiteSpace(i.Origin)))
            foreach (var f in ip.Files) byFile[f] = ip.Origin!;
        if (byFile.Count == 0) return;
        foreach (var grp in cat.Assets.Where(a => !a.IsInContainer).GroupBy(a => a.PackKey, StringComparer.OrdinalIgnoreCase))
        {
            var origin = grp.Select(a => byFile.GetValueOrDefault(a.Path)).FirstOrDefault(o => o != null);
            if (origin == null) continue;
            var p = cat.Packs.FirstOrDefault(x => x.Key.Equals(grp.Key, StringComparison.OrdinalIgnoreCase));
            if (p != null && string.IsNullOrWhiteSpace(p.Origin)) p.Origin = origin;
        }
    }

    private IEnumerable<FileInfo> EnumerateFiles()
    {
        var opts = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System };
        var stack = new Stack<DirectoryInfo>();
        stack.Push(new DirectoryInfo(_root));
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            IEnumerable<FileSystemInfo> children;
            try { children = dir.EnumerateFileSystemInfos("*", opts).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var c in children)
            {
                if (c is DirectoryInfo d)
                {
                    if (d.Name.Equals(PackDetector.AppFolder, StringComparison.OrdinalIgnoreCase)) continue;
                    if (d.Parent?.FullName.TrimEnd('\\', '/') == _root.TrimEnd('\\', '/')
                        && (d.Name.Equals(PackDetector.BlendSourcesFolder, StringComparison.OrdinalIgnoreCase)
                            || d.Name.Equals(PackDetector.LicensesFolder, StringComparison.OrdinalIgnoreCase))) continue; // hidden on purpose
                    if (d.Name.Equals("$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase) || d.Name.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase)) continue;
                    stack.Push(d);
                }
                else if (c is FileInfo f && !Classifier.IsIgnored(f.Name))
                {
                    yield return f;
                }
            }
        }
    }

    private IEnumerable<AssetRecord> ReadFile(FileInfo fi, string rel, CancellationToken ct)
    {
        var ext = fi.Extension.ToLowerInvariant();
        var kind = Classifier.Classify(rel);
        var packKey = PackDetector.PackKeyFor(rel);
        var rec = new AssetRecord
        {
            Id = rel, Path = rel, Name = fi.Name, Extension = ext, Kind = kind,
            Size = fi.Length, Modified = fi.LastWriteTimeUtc, PackKey = packKey,
        };

        if (kind is not (AssetKind.UnityPackage or AssetKind.Archive or AssetKind.Video))
        {
            var info = ContentInspector.InspectFile(fi.FullName, computeHash: false);
            Apply(rec, info);
        }
        yield return rec;

        if (kind == AssetKind.UnityPackage && _options.ReadUnityPackages)
        {
            foreach (var e in UnityPackageReader.List(fi.FullName, ct))
            {
                if (!e.HasAsset || e.PathName == null) continue; // folder entry
                var inner = e.PathName;
                var child = new AssetRecord
                {
                    Id = AssetRecord.MakeId(rel, inner), Path = rel, InnerPath = inner,
                    Name = System.IO.Path.GetFileName(inner), Extension = System.IO.Path.GetExtension(inner).ToLowerInvariant(),
                    Kind = Classifier.Classify(inner), Size = e.Size, Modified = fi.LastWriteTimeUtc,
                    PackKey = packKey, UnityGuid = e.Guid,
                };
                if (e.Content != null)
                {
                    Apply(child, e.Content);
                    child.FullHash = e.Content.Sha256;
                }
                if (e.MetaGuids is { Count: > 0 })
                    child.DependsOnGuids = (child.DependsOnGuids ?? new()).Union(e.MetaGuids).ToList();
                yield return child;
            }
        }
        else if (kind == AssetKind.Archive && _options.ReadArchives)
        {
            foreach (var e in ArchiveReader.List(fi.FullName))
            {
                var name = System.IO.Path.GetFileName(e.Path);
                if (Classifier.IsIgnored(name) || e.Path.StartsWith("__MACOSX/", StringComparison.Ordinal)) continue;
                yield return new AssetRecord
                {
                    Id = AssetRecord.MakeId(rel, e.Path), Path = rel, InnerPath = e.Path, Name = name,
                    Extension = System.IO.Path.GetExtension(name).ToLowerInvariant(), Kind = Classifier.Classify(e.Path),
                    Size = e.Size, Modified = e.Modified?.ToUniversalTime() ?? fi.LastWriteTimeUtc, PackKey = packKey, Crc32 = e.Crc,
                };
            }
        }
    }

    private static void Apply(AssetRecord rec, ContentInfo info)
    {
        rec.Width = info.Width; rec.Height = info.Height;
        rec.DurationSeconds = info.Duration; rec.SampleRate = info.SampleRate; rec.Channels = info.Channels;
        if (info.Guids is { Count: > 0 }) rec.DependsOnGuids = info.Guids;
        if (info.ReferencedFiles is { Count: > 0 }) rec.ReferencedFiles = info.ReferencedFiles;
    }

    private List<PackInfo> BuildPacks(List<AssetRecord> assets, Dictionary<string, PackInfo> oldPacks)
    {
        var packs = new List<PackInfo>();
        foreach (var g in assets.GroupBy(a => a.PackKey, StringComparer.OrdinalIgnoreCase))
        {
            var list = g.ToList();
            oldPacks.TryGetValue(g.Key, out var prev);
            var p = new PackInfo
            {
                Key = g.Key, SourceOnly = prev?.SourceOnly,
                SourceType = Classifier.Classify(g.Key) switch
                {
                    AssetKind.UnityPackage => "UnityPackage",
                    AssetKind.Archive => "Zip",
                    _ => list.Count == 1 && !list[0].IsInContainer && list[0].Path == g.Key ? "File" : "Folder",
                },
                FileCount = list.Count(a => !(a.Kind is AssetKind.UnityPackage or AssetKind.Archive && !a.IsInContainer)),
                TotalBytes = list.Where(a => !a.IsInContainer).Sum(a => a.Size),
            };
            if (prev is { UserEdited: true })
            {
                p.Name = prev.Name; p.Vendor = prev.Vendor; p.Licence = prev.Licence; p.Domain = prev.Domain; p.Notes = prev.Notes; p.UserEdited = true;
                p.Origin = prev.Origin;
                p.LicenceFile = ReadLicenceText(list).File;
            }
            else
            {
                var contents = list.Where(a => a.IsInContainer || !(a.Kind is AssetKind.UnityPackage or AssetKind.Archive)).ToList();
                p.Name = PackDetector.NiceName(g.Key);
                var (licenceText, licenceFile) = ReadLicenceText(list);
                var (vendor, licence) = PackDetector.GuessVendor(g.Key, list.Select(a => a.InnerPath ?? a.Path), licenceText);
                p.LicenceFile = licenceFile;
                // Organised packs carry the vendor in their path (Domain/Vendor/Pack).
                var segs = g.Key.Split('/');
                if (vendor == "Unknown" && segs.Length == 3 && PackDetector.Domains.Contains(segs[0])) vendor = segs[1];
                p.Vendor = vendor; p.Licence = licence;
                p.Domain = segs.Length == 3 && PackDetector.Domains.Contains(segs[0]) ? segs[0] : PackDetector.GuessDomain(p.Name, contents);
                p.Notes = prev?.Notes;
                p.Origin = prev?.Origin;
            }
            packs.Add(p);
        }
        ShareVendors(packs);
        return packs.OrderBy(p => p.Vendor).ThenBy(p => p.Name).ToList();
    }

    /// <summary>
    /// A zip in _Archives and the folder extracted from it are the same pack, but only the folder has readable
    /// licence files. When same-name packs disagree only because some are "Unknown", copy the known vendor across.
    /// Packs you edited by hand are never overwritten, but they do count as the source.
    /// </summary>
    internal static void ShareVendors(List<PackInfo> packs)
    {
        foreach (var grp in packs.GroupBy(p => PackDetector.MatchKey(p.Name)))
        {
            if (grp.Key.Length == 0) continue;
            var known = grp.Where(p => p.Vendor != "Unknown").Select(p => (p.Vendor, p.Licence)).Distinct().ToList();
            if (known.Count != 1) continue; // none known, or they disagree: leave for a person to decide
            foreach (var p in grp.Where(p => p.Vendor == "Unknown" && !p.UserEdited))
            {
                p.Vendor = known[0].Vendor;
                if (p.Licence == "Unknown") p.Licence = known[0].Licence;
            }
        }
    }

    /// <summary>
    /// Reads up to a few small licence/readme text files in a pack (loose, or inside a zip/rar/7z) to help spot vendor and
    /// licence. Licence files come first, shallowest first. Also returns where the first licence file is.
    /// </summary>
    private (string? Text, string? File) ReadLicenceText(List<AssetRecord> list)
    {
        static bool Named(AssetRecord a) => a.Name.Contains("licen", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("readme", StringComparison.OrdinalIgnoreCase)
                                            || a.Name.Contains("eula", StringComparison.OrdinalIgnoreCase);
        var picks = list.Where(a => a.Size < 200_000 && a.Extension is ".txt" or ".md" && Named(a)
                                    && (!a.IsInContainer || a.UnityGuid == null))
            .OrderBy(a => a.Name.Contains("licen", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("eula", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(a => (a.InnerPath ?? a.Path).Count(c => c == '/'))
            .Take(3).ToList();
        var sb = new StringBuilder();
        string? file = null;
        foreach (var a in picks)
        {
            try
            {
                string text;
                if (a.IsInContainer)
                {
                    using var z = SharpCompress.Archives.ArchiveFactory.OpenArchive(Full(a.Path)); // zip, rar or 7z
                    var e = z.Entries.FirstOrDefault(x => !x.IsDirectory && x.Key?.Replace('\\', '/') == a.InnerPath);
                    if (e == null || e.Size > 200_000) continue;
                    using var r = new StreamReader(e.OpenEntryStream());
                    text = r.ReadToEnd();
                }
                else text = File.ReadAllText(Full(a.Path));
                sb.AppendLine(text);
                if (file == null && !a.Name.Contains("readme", StringComparison.OrdinalIgnoreCase)) file = a.DisplayPath;
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or SharpCompress.Common.ArchiveException) { }
        }
        return sb.Length == 0 ? (null, null) : (sb.ToString(), file);
    }

    public string Rel(string full) => System.IO.Path.GetRelativePath(_root, full).Replace('\\', '/');
    public string Full(string rel) => System.IO.Path.Combine(_root, rel.Replace('/', System.IO.Path.DirectorySeparatorChar));
}
