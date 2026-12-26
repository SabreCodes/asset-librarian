using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using AssetLibrarian.Core.Export;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Scanning;
using SharpCompress.Archives;
using SharpCompress.Common;

namespace AssetLibrarian.Core.Projects;

public sealed class ProjectImportReport
{
    public int Written { get; set; }
    /// <summary>Already in the project (same path, or same Unity id somewhere else): the project's copy is kept.</summary>
    public int AlreadyThere { get; set; }
    public long Bytes { get; set; }
    public List<string> WrittenRels { get; } = new();
    /// <summary>Files that didn't make it, each with why.</summary>
    public List<string> Problems { get; } = new();
    /// <summary>Things worth knowing about files that were handled, e.g. a size that isn't the one listed.</summary>
    public List<string> Notes { get; } = new();
}

/// <summary>
/// Sends the files of a <see cref="ProjectImportList"/> from the original archives into a Unity project. Archives are only read.
/// Nothing in the project is overwritten, and every file written is recorded on a project link (one per source), so Projects
/// can take them out again.
/// </summary>
public static class ProjectImporter
{
    private sealed class Wanted
    {
        public required ImportListFile File;
        public required ProjectLink Link;
        public required ImportListSource Source;
        public bool Done;
    }

    /// <summary>One file on disk or inside an archive that has to be read, and what's wanted from it.</summary>
    private sealed class Node
    {
        public readonly Dictionary<string, Node> Inner = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, List<Wanted>> Files = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>This is a Unity package: what to take out of it, by guid.</summary>
        public readonly Dictionary<string, List<Wanted>> Guids = new(StringComparer.OrdinalIgnoreCase);
        public IEnumerable<Wanted> All => Files.Values.Concat(Guids.Values).SelectMany(x => x).Concat(Inner.Values.SelectMany(n => n.All));
    }

    private sealed class Run
    {
        public required string Project;
        public required string TempDir;
        public required ProjectImportReport Report;
        public required Dictionary<string, string> GuidPaths;
        public required Dictionary<string, ProjectCopy> Owned;
        public IProgress<ScanProgress>? Progress;
        public CancellationToken Ct;
        public int Total, Handled;
        public void Step(string name) => Progress?.Report(new ScanProgress("Sending", Math.Min(++Handled, Total), Total, name));
    }

    /// <summary>Full path of something under the archive folder, or null when the list points outside it.</summary>
    public static string? UnderRoot(string archiveRoot, string rel)
    {
        if (Path.IsPathRooted(rel) || rel.Contains(':')) return null;
        var full = Path.GetFullPath(Path.Combine(archiveRoot, rel.Replace('/', Path.DirectorySeparatorChar)));
        return PathSafety.IsInside(full, archiveRoot) ? full : null;
    }

    public static ProjectImportReport Send(ProjectImportList list, string archiveRoot, string project, IReadOnlySet<string> groups,
        IReadOnlyCollection<ImportListSource> sources, Func<ImportListSource, string?>? licenceOf = null,
        IProgress<ScanProgress>? progress = null, CancellationToken ct = default, string? tempBase = null)
    {
        if (!UnityExporter.IsUnityProject(project)) throw new InvalidOperationException("That folder isn't a Unity project (it needs Assets and ProjectSettings folders).");
        if (!Directory.Exists(archiveRoot)) throw new DirectoryNotFoundException($"Can't find the archive folder {archiveRoot}.");
        var report = new ProjectImportReport();
        var manifest = ProjectSync.Load(project);
        progress?.Report(new ScanProgress("Checking what the project already has", 0, 0, ""));
        var run = new Run
        {
            Project = project, Report = report, Progress = progress, Ct = ct,
            TempDir = Path.Combine(tempBase ?? Path.GetTempPath(), "AssetLibrarian-import-" + Guid.NewGuid().ToString("N")),
            GuidPaths = GuidsInProject(project, ct),
            Owned = manifest.Links.SelectMany(l => l.Copies).GroupBy(c => c.Rel, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase),
        };

        var archives = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
        var loose = new List<Wanted>();
        foreach (var s in list.Sources.Where(sources.Contains))
        {
            var files = s.Files.Where(f => ProjectImportList.IsSelected(f, groups)).ToList();
            if (files.Count == 0) continue;
            run.Total += files.Count;
            var link = manifest.Links.FirstOrDefault(l => l.IsImport && l.ImportedFrom!.Equals(s.Key, StringComparison.OrdinalIgnoreCase));
            if (link == null)
                manifest.Links.Add(link = new ProjectLink { Library = Path.GetFullPath(archiveRoot), ImportedFrom = s.Key, AssetPath = s.Key, Name = s.Name, Kind = AssetKind.Other });
            link.Licence = licenceOf?.Invoke(s) ?? link.Licence;
            var wanted = files.Select(f => new Wanted { File = f, Link = link, Source = s }).ToList();
            if (s.IsLoose) { loose.AddRange(wanted); continue; }
            // Sources that share an archive are read from it in one go.
            var level = archives; Node? node = null;
            foreach (var step in s.Chain)
            {
                if (!level.TryGetValue(step, out node)) level[step] = node = new Node();
                level = node.Inner;
            }
            var into = s.IsUnityPackage ? node!.Guids : node!.Files;
            foreach (var w in wanted)
            {
                var key = s.IsUnityPackage ? w.File.Guid! : w.File.Path;
                if (!into.TryGetValue(key, out var same)) into[key] = same = new();
                same.Add(w);
            }
        }

        try
        {
            foreach (var w in loose)
            {
                ct.ThrowIfCancellationRequested();
                var full = UnderRoot(archiveRoot, w.File.Path);
                if (AlreadyThere(run, w)) continue;
                if (full == null || !File.Exists(full)) { Fail(run, w, full == null ? "is outside the archive folder" : "isn't in the archive folder"); continue; }
                try { using var src = File.OpenRead(full); Place(run, w, src, null); }
                catch (Exception e) when (e is not OperationCanceledException) { Fail(run, w, e.Message); }
            }
            foreach (var (rel, node) in archives)
            {
                ct.ThrowIfCancellationRequested();
                // What the project already has isn't worth opening an archive for.
                foreach (var w in node.All.ToList()) AlreadyThere(run, w);
                if (node.All.All(w => w.Done)) continue;
                var full = UnderRoot(archiveRoot, rel);
                if (full == null || !File.Exists(full)) { FailAll(run, node, full == null ? $"{rel} is outside the archive folder" : $"can't find {rel}"); continue; }
                Read(run, rel, node, () => File.OpenRead(full), full);
                Save(project, manifest); // files placed so far stay tracked, whatever happens next
            }
        }
        finally
        {
            Save(project, manifest);
            if (Directory.Exists(run.TempDir)) try { Directory.Delete(run.TempDir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            UnityExporter.RequestRefresh(project, report.WrittenRels);
        }
        return report;
    }

    private static void Save(string project, ProjectManifest m)
    {
        // A source that put nothing in the project (all of it was there, or nothing was found) needs no link. The links stay in
        // m itself: this also runs between archives, when later sources haven't had their turn yet.
        var saved = new ProjectManifest { Version = m.Version, Links = m.Links.Where(l => !l.IsImport || l.Copies.Count > 0).ToList() };
        if (saved.Links.Count > 0 || File.Exists(ProjectSync.ManifestPath(project))) ProjectSync.Save(project, saved);
    }

    /// <summary>Reads one archive or package. A damaged one is reported and doesn't stop the rest.</summary>
    private static void Read(Run run, string name, Node node, Func<Stream> open, string? onDisk)
    {
        try
        {
            if (node.Guids.Count > 0) { using var s = open(); ReadPackage(run, node, s); }
            if (node.Files.Count > 0 || node.Inner.Count > 0) ReadArchive(run, node, onDisk!);
            FailAll(run, node, "isn't in " + name);
        }
        catch (Exception e) when (e is not OperationCanceledException) { FailAll(run, node, $"couldn't be read from {name}: {e.Message}"); }
    }

    private static void ReadArchive(Run run, Node node, string file)
    {
        using var archive = ArchiveFactory.OpenArchive(file);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int left = node.Files.Count + node.Inner.Count;
        void Visit(string? key, long size, Func<Stream> open)
        {
            run.Ct.ThrowIfCancellationRequested();
            if (key == null) return;
            key = key.Replace('\\', '/');
            if (key.StartsWith("./", StringComparison.Ordinal)) key = key[2..];
            bool file = node.Files.TryGetValue(key, out var wanted), inner = node.Inner.TryGetValue(key, out var child);
            if (!(file || inner) || !seen.Add(key)) return;
            left -= (file ? 1 : 0) + (inner ? 1 : 0);
            var todo = wanted?.Where(w => !w.Done).ToList() ?? new();
            bool enter = inner && child!.All.Any(w => !w.Done);
            if (todo.Count == 0 && !enter) return;
            if (enter && todo.Count == 0 && child!.Files.Count == 0 && child.Inner.Count == 0) { Read(run, key, child, open, null); return; } // a Unity package: read as it unpacks
            if (!enter && todo.Count == 1)
            {
                try { using var one = open(); Place(run, todo[0], one, null); }
                catch (Exception e) when (e is not OperationCanceledException) { Fail(run, todo[0], $"couldn't be copied: {e.Message}"); }
                return;
            }
            // An archive in an archive has to be a real file to be opened; so does a file that goes to several places.
            Directory.CreateDirectory(run.TempDir);
            if (size > 0 && FreeSpace(run.TempDir) is { } free && free < size)
                throw new IOException($"not enough free space to unpack {Path.GetFileName(key)} (it needs {CatalogueExporter.Bytes(size)} in {Path.GetTempPath()})");
            var tmp = Path.Combine(run.TempDir, Guid.NewGuid().ToString("N") + Path.GetExtension(key));
            try
            {
                using (var src = open())
                using (var dst = File.Create(tmp)) Copy(src, dst, null, run.Ct);
                foreach (var w in todo) { using var again = File.OpenRead(tmp); Place(run, w, again, null); }
                if (enter) Read(run, key, child!, () => File.OpenRead(tmp), tmp);
            }
            finally { File.Delete(tmp); }
        }
        // Solid archives only unpack front to back: jumping between entries would start over for each file.
        if (archive.IsSolid || archive.Type == ArchiveType.SevenZip)
        {
            using var reader = archive.ExtractAllEntries();
            while (left > 0 && reader.MoveToNextEntry())
                if (!reader.Entry.IsDirectory) Visit(reader.Entry.Key, reader.Entry.Size, reader.OpenEntryStream);
        }
        else
            foreach (var e in archive.Entries)
            {
                if (left == 0) break;
                if (!e.IsDirectory) Visit(e.Key, e.Size, e.OpenEntryStream);
            }
    }

    private static void ReadPackage(Run run, Node node, Stream package)
    {
        using var gz = new GZipStream(package, CompressionMode.Decompress);
        using var tar = new TarReader(gz);
        var metas = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        // Assets that came before their .meta wait here: Unity must never see one without the other, or it makes a new id.
        var waiting = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int left = node.Guids.Count(g => g.Value.Any(w => !w.Done));
        try
        {
            while (left > 0 && tar.GetNextEntry() is { } te)
            {
                run.Ct.ThrowIfCancellationRequested();
                if (te.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)) continue;
                var n = te.Name.Replace('\\', '/');
                if (n.StartsWith("./", StringComparison.Ordinal)) n = n[2..];
                if (n.IndexOf('/') != 32 || !node.Guids.TryGetValue(n[..32], out var wanted) || wanted.All(w => w.Done)) continue;
                var (guid, part) = (n[..32], n[33..]);
                var data = te.DataStream ?? Stream.Null; // an empty file has no data
                if (part == "asset.meta")
                {
                    using var ms = new MemoryStream();
                    data.CopyTo(ms);
                    metas[guid] = ms.ToArray();
                    if (!waiting.Remove(guid, out var tmp)) continue;
                    using (var src = File.OpenRead(tmp)) PlaceAll(wanted, src, metas[guid]);
                    File.Delete(tmp);
                    left--;
                }
                else if (part == "asset")
                {
                    if (metas.TryGetValue(guid, out var meta)) { PlaceAll(wanted, data, meta); left--; continue; }
                    Directory.CreateDirectory(run.TempDir);
                    var tmp = Path.Combine(run.TempDir, guid + ".asset");
                    using (var dst = File.Create(tmp)) Copy(data, dst, null, run.Ct);
                    waiting[guid] = tmp;
                }
            }
            foreach (var guid in waiting.Keys)
                foreach (var w in node.Guids[guid].Where(w => !w.Done)) Fail(run, w, "has no .meta in its package, so other files couldn't find it");
        }
        finally { foreach (var tmp in waiting.Values) File.Delete(tmp); }

        // One id can only be in a project once: the first place listed gets it, any other counts as already there.
        void PlaceAll(List<Wanted> wanted, Stream src, byte[] meta)
        {
            var first = wanted.First(w => !w.Done);
            try { Place(run, first, src, meta); }
            catch (Exception e) when (e is not OperationCanceledException) { Fail(run, first, $"couldn't be copied: {e.Message}"); }
            foreach (var w in wanted.Where(w => !w.Done)) if (!AlreadyThere(run, w)) Fail(run, w, "is listed twice");
        }
    }

    /// <summary>Keeps the project's copy when it has the file: the same Unity id anywhere, or anything at that path.</summary>
    private static bool AlreadyThere(Run run, Wanted w)
    {
        if (w.Done) return true;
        var rel = w.File.Target;
        bool sameId = false;
        if (w.Source.IsUnityPackage && run.GuidPaths.TryGetValue(w.File.Guid!, out var at)) { rel = at; sameId = true; }
        else if (!File.Exists(Full(run.Project, rel))) return false;
        if (w.Source.IsUnityPackage && !sameId)
            run.Report.Notes.Add($"{rel}: the project has a different file here (another Unity id), which was kept. Prefabs that need the listed one may show missing parts.");
        // A copy another link put there is shared: it stays until the last link that uses it goes.
        if (run.Owned.TryGetValue(rel, out var copy)) Track(w.Link, copy);
        run.Report.AlreadyThere++;
        w.Done = true;
        run.Step(rel);
        return true;
    }

    private static void Place(Run run, Wanted w, Stream src, byte[]? meta)
    {
        if (AlreadyThere(run, w)) return;
        var rel = w.File.Target;
        var full = Full(run.Project, rel);
        if (!ProjectImportList.SafeTarget(rel) || !PathSafety.IsInside(full, run.Project)) { Fail(run, w, "goes outside the project"); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        // Written under a name Unity ignores (.tmp), then renamed, so a cancel or crash never leaves half a file.
        var tmp = full + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long size;
            using (var dst = new FileStream(tmp, FileMode.CreateNew)) size = Copy(src, dst, sha, run.Ct);
            if (meta != null)
            {
                if (!File.Exists(full + ".meta")) { using var ms = new FileStream(full + ".meta", FileMode.CreateNew); ms.Write(meta); }
                else if (GuidIn(full + ".meta") is { } other && !other.Equals(w.File.Guid, StringComparison.OrdinalIgnoreCase))
                    run.Report.Notes.Add($"{rel}: a leftover .meta file with another Unity id was kept. Prefabs that need this file may show missing parts.");
            }
            File.Move(tmp, full, overwrite: false);
            var copy = new ProjectCopy
            {
                Rel = rel, Size = size, Sha256 = Convert.ToHexString(sha.GetHashAndReset()), WrittenUtc = File.GetLastWriteTimeUtc(full),
            };
            run.Owned[rel] = copy;
            Track(w.Link, copy);
            if (w.Source.IsUnityPackage) run.GuidPaths[w.File.Guid!] = rel;
            if (w.File.Size is { } listed && listed != size)
                run.Report.Notes.Add($"{rel}: {size:N0} bytes, but the list says {listed:N0}. The archive may be another version.");
            run.Report.Written++; run.Report.Bytes += size;
            run.Report.WrittenRels.Add(rel);
            w.Done = true;
            run.Step(rel);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    private static void Track(ProjectLink link, ProjectCopy copy)
    {
        // Re-sending a file that was taken out: its record is renewed.
        link.Copies.RemoveAll(c => c.Rel.Equals(copy.Rel, StringComparison.OrdinalIgnoreCase));
        link.Copies.Add(new ProjectCopy { Rel = copy.Rel, Size = copy.Size, Sha256 = copy.Sha256, WrittenUtc = copy.WrittenUtc });
    }

    private static void Fail(Run run, Wanted w, string why)
    {
        run.Report.Problems.Add($"{w.Source.Name}: {w.File.Path} {why}");
        w.Done = true;
        run.Step(w.File.Path);
    }

    private static void FailAll(Run run, Node node, string why)
    {
        foreach (var w in node.All.Where(w => !w.Done).ToList()) Fail(run, w, why);
    }

    private static string Full(string project, string rel) => Path.GetFullPath(Path.Combine(project, rel.Replace('/', Path.DirectorySeparatorChar)));

    private static long Copy(Stream src, Stream dst, IncrementalHash? sha, CancellationToken ct)
    {
        var buf = new byte[1 << 17]; long n = 0; int r;
        while ((r = src.Read(buf, 0, buf.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            dst.Write(buf, 0, r);
            sha?.AppendData(buf, 0, r);
            n += r;
        }
        return n;
    }

    /// <summary>Free bytes on the drive a folder is on, or null when Windows can't say (some network drives).</summary>
    public static long? FreeSpace(string folder)
    {
        try { return new DriveInfo(Path.GetFullPath(folder)).AvailableFreeSpace; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    /// <summary>Unity id → project path of every asset in Assets and Packages. A .meta whose file is gone doesn't count.</summary>
    public static Dictionary<string, string> GuidsInProject(string project, CancellationToken ct = default)
    {
        var found = new System.Collections.Concurrent.ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        foreach (var top in new[] { "Assets", "Packages" }.Select(t => Path.Combine(project, t)).Where(Directory.Exists))
            Parallel.ForEach(Directory.EnumerateFiles(top, "*.meta", opts), new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 8) }, meta =>
            {
                var asset = meta[..^5];
                if ((File.Exists(asset) || Directory.Exists(asset)) && GuidIn(meta) is { } g)
                    found.TryAdd(g, Path.GetRelativePath(project, asset).Replace('\\', '/'));
            });
        return new Dictionary<string, string>(found, StringComparer.OrdinalIgnoreCase);
    }

    private static string? GuidIn(string metaFile)
    {
        try { return File.ReadLines(metaFile).Take(5).FirstOrDefault(l => l.StartsWith("guid:", StringComparison.Ordinal))?[5..].Trim(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
