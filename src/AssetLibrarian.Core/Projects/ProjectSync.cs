using System.Security.Cryptography;
using System.Text.Json;
using AssetLibrarian.Core.Export;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using AssetLibrarian.Core.Scanning;

namespace AssetLibrarian.Core.Projects;

/// <summary>A file the app put into the Unity project for a link. Only files listed here are ever removed again.</summary>
public sealed class ProjectCopy
{
    /// <summary>Path inside the Unity project, such as Assets/ThirdParty/Synty/.../Car.fbx.</summary>
    public string Rel { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    /// <summary>When the copy was last written, so a status check only re-hashes files that were touched since.</summary>
    public DateTime? WrittenUtc { get; set; }
    /// <summary>The library asset this copy came from (the linked asset or one of the files it needs).</summary>
    public string? SourceId { get; set; }
}

/// <summary>An asset linked to a project. The file stays in the library; the project gets copies.</summary>
public sealed class ProjectLink
{
    /// <summary>Root folder of the library the asset lives in.</summary>
    public string Library { get; set; } = "";
    public string AssetId { get; set; } = "";
    /// <summary>Library-relative path when linked, used to find the asset again if its id changed.</summary>
    public string AssetPath { get; set; } = "";
    public string? InnerPath { get; set; }
    public string Name { get; set; } = "";
    public AssetKind Kind { get; set; }
    public DateTime Added { get; set; } = DateTime.Now;
    public List<ProjectCopy> Copies { get; set; } = new();
    /// <summary>Colours of a texture-sheet model sent to the project (null: all of them).</summary>
    public List<string>? Colours { get; set; }
}

/// <summary>Saved as AssetLibrarian.links.json in the Unity project folder (next to Assets, which Unity doesn't import),
/// so the links travel with the project, including in its git repo.</summary>
public sealed class ProjectManifest
{
    public int Version { get; set; } = 1;
    public List<ProjectLink> Links { get; set; } = new();
}

public enum LinkState { InUnity, MissingInUnity, ChangedInUnity, NotInLibrary }

public sealed class LinkStatus
{
    public LinkState State { get; set; }
    public int Present { get; set; }
    public int Missing { get; set; }
    public int Changed { get; set; }
    public string Text => State switch
    {
        LinkState.NotInLibrary => "Can't find it in the library any more",
        LinkState.MissingInUnity => $"{Missing} file(s) missing in Unity — Put back missing files restores them",
        LinkState.ChangedInUnity => $"In Unity ({Changed} file(s) edited there, they're kept as they are)",
        _ => $"In Unity ({Present} file(s))",
    };
}

/// <summary>What removing links would do. Nothing is touched until <see cref="ProjectSync.Remove"/> runs it.</summary>
public sealed class RemovalPlan
{
    public List<ProjectLink> Links { get; } = new();
    /// <summary>Copies that go (each with its .meta) to the library's _ToDelete folder.</summary>
    public List<string> ToMove { get; } = new();
    /// <summary>Copies another linked asset still uses.</summary>
    public List<string> Shared { get; } = new();
    /// <summary>Copies edited inside Unity since the app put them there: left alone.</summary>
    public List<string> Edited { get; } = new();
    public long Bytes { get; set; }
}

public sealed class SyncReport
{
    public int Written { get; set; }
    public int AlreadyThere { get; set; }
    public List<string> WrittenRels { get; } = new();
    public List<string> PackagesToOpen { get; } = new();
    public List<string> Problems { get; } = new();
}

/// <summary>Links library assets to a Unity project, keeps copies in step, and removes the copies again.</summary>
public static class ProjectSync
{
    public const string ManifestName = "AssetLibrarian.links.json";
    public const string RemovedLogName = "removed-from-project.json";

    public static string ManifestPath(string project) => Path.Combine(project, ManifestName);

    public static ProjectManifest Load(string project)
    {
        var file = ManifestPath(project);
        if (!File.Exists(file)) return new ProjectManifest();
        return JsonSerializer.Deserialize<ProjectManifest>(File.ReadAllText(file), Json.Options) ?? new ProjectManifest();
    }

    public static void Save(string project, ProjectManifest m)
    {
        var file = ManifestPath(project);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(m, Json.Pretty));
        File.Move(file + ".tmp", file, overwrite: true);
    }

    public static string Sha256(string file)
    {
        using var fs = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    /// <summary>An asset plus everything it needs in a project: required relations, its group's textures and
    /// materials (following a material to its textures), and texture variants.</summary>
    public static List<AssetRecord> Needs(AssetRecord a, Catalogue cat, RelationFinder relations, GroupIndex? groups = null)
    {
        var byId = cat.Assets.GroupBy(x => x.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var g = (groups ?? new GroupIndex(cat, relations)).GroupFor(a.Id);
        var extra = g == null ? Enumerable.Empty<string>() : g.RelatedIds.Concat(g.Variants?.SelectMany(v => v.TextureIds) ?? Enumerable.Empty<string>())
            .Concat(g.Shapes?.Select(x => x.AssetId) ?? Enumerable.Empty<string>());
        return relations.Closure(new[] { a }.Concat(extra.Select(byId.GetValueOrDefault).OfType<AssetRecord>()), includeSuggested: false);
    }

    public static ProjectLink? Find(ProjectManifest m, string library, AssetRecord a) =>
        m.Links.FirstOrDefault(l => AppSettings.SamePath(l.Library, library) && l.AssetId.Equals(a.Id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Finds a link's asset in its library's catalogue: by id, else by path (ids can change when a file moves).</summary>
    public static AssetRecord? Resolve(ProjectLink link, Catalogue cat) =>
        cat.Assets.FirstOrDefault(a => a.Id.Equals(link.AssetId, StringComparison.OrdinalIgnoreCase))
        ?? cat.Assets.FirstOrDefault(a => a.Path.Equals(link.AssetPath, StringComparison.OrdinalIgnoreCase)
                                          && string.Equals(a.InnerPath, link.InnerPath, StringComparison.OrdinalIgnoreCase));

    /// <summary>Links the assets and copies each one (with the files it needs) into the project.
    /// <paramref name="closureOf"/> returns an asset plus everything it needs (textures, materials).</summary>
    public static SyncReport Link(string project, ProjectManifest m, LibraryPaths paths, Catalogue cat,
        IEnumerable<AssetRecord> assets, Func<AssetRecord, IReadOnlyCollection<AssetRecord>> closureOf,
        string exportBase = "Assets/ThirdParty", CancellationToken ct = default)
    {
        var report = new SyncReport();
        foreach (var a in assets)
        {
            ct.ThrowIfCancellationRequested();
            var link = Find(m, paths.Root, a);
            if (link == null)
            {
                link = new ProjectLink { Library = paths.Root, AssetId = a.Id, AssetPath = a.Path, InnerPath = a.InnerPath, Name = a.Name, Kind = a.Kind };
                m.Links.Add(link);
            }
            CopyInto(project, m, link, paths, cat, closureOf(a), exportBase, report, ct);
        }
        Save(project, m);
        UnityExporter.RequestRefresh(project, report.WrittenRels);
        return report;
    }

    /// <summary>Puts back any copy that's missing from Unity and adds files a linked asset now needs. Never overwrites.</summary>
    public static SyncReport Sync(string project, ProjectManifest m, Func<string, (LibraryPaths Paths, Catalogue Cat)?> library,
        Func<AssetRecord, LibraryPaths, Catalogue, IReadOnlyCollection<AssetRecord>> closureOf,
        string exportBase = "Assets/ThirdParty", CancellationToken ct = default)
    {
        var report = new SyncReport();
        foreach (var link in m.Links)
        {
            ct.ThrowIfCancellationRequested();
            var lib = library(link.Library);
            var a = lib == null ? null : Resolve(link, lib.Value.Cat);
            if (lib == null || a == null) { report.Problems.Add($"{link.Name}: can't find it in its library ({link.Library})"); continue; }
            link.AssetId = a.Id; link.AssetPath = a.Path;
            CopyInto(project, m, link, lib.Value.Paths, lib.Value.Cat, closureOf(a, lib.Value.Paths, lib.Value.Cat), exportBase, report, ct);
        }
        // Nothing linked: don't create the links file in a project that has none.
        if (m.Links.Count > 0 || File.Exists(ManifestPath(project))) Save(project, m);
        UnityExporter.RequestRefresh(project, report.WrittenRels);
        return report;
    }

    private static void CopyInto(string project, ProjectManifest m, ProjectLink link, LibraryPaths paths, Catalogue cat,
        IReadOnlyCollection<AssetRecord> closure, string exportBase, SyncReport report, CancellationToken ct)
    {
        // A whole .unitypackage is unpacked entry by entry, so every file is tracked (and can be removed again).
        var expanded = closure.SelectMany(x => x.Kind == AssetKind.UnityPackage && !x.IsInContainer
            ? cat.Assets.Where(e => e.UnityGuid != null && e.Path.Equals(x.Path, StringComparison.OrdinalIgnoreCase))
            : new[] { x }).ToList();
        var r = UnityExporter.Export(expanded, cat, paths, project, exportBase, null, ct, requestRefresh: false);
        report.WrittenRels.AddRange(r.Placed.Where(p => p.Written).Select(p => p.Rel));
        report.PackagesToOpen.AddRange(r.PackagesToOpen);
        foreach (var e in r.Errors) report.Problems.Add(e);
        report.Written += r.Placed.Count(p => p.Written && !p.Rel.EndsWith(".meta", StringComparison.OrdinalIgnoreCase));
        report.AlreadyThere += r.Placed.Count(p => !p.Written && !p.Rel.EndsWith(".meta", StringComparison.OrdinalIgnoreCase));
        var owned = m.Links.Where(l => l != link).SelectMany(l => l.Copies).GroupBy(c => c.Rel, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        foreach (var p in r.Placed)
        {
            if (link.Copies.Any(c => c.Rel.Equals(p.Rel, StringComparison.OrdinalIgnoreCase))) continue;
            ProjectCopy? copy = null;
            if (p.Written)
            {
                var full = Path.Combine(project, p.Rel);
                var fi = new FileInfo(full);
                copy = new ProjectCopy { Rel = p.Rel, Size = fi.Length, Sha256 = Sha256(full), SourceId = p.SourceId, WrittenUtc = fi.LastWriteTimeUtc };
            }
            else if (owned.TryGetValue(p.Rel, out var other))
                copy = new ProjectCopy { Rel = other.Rel, Size = other.Size, Sha256 = other.Sha256, SourceId = p.SourceId, WrittenUtc = other.WrittenUtc };
            // A file that was already there and isn't one of ours belongs to the user: never tracked, never removed.
            if (copy != null) link.Copies.Add(copy);
        }
    }

    private static bool Edited(string project, ProjectCopy c)
    {
        if (c.Size == MadeInUnity) return false; // a material the Unity add-on made: nothing to compare with
        return EditedFile(project, c);
    }

    private static bool EditedFile(string project, ProjectCopy c)
    {
        var full = Path.Combine(project, c.Rel);
        if (!File.Exists(full)) return false;
        if (c.Rel.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) return false; // Unity rewrites .meta files itself
        return new FileInfo(full).Length != c.Size || !Sha256(full).Equals(c.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary><see cref="ProjectCopy.Size"/> of a file the Unity add-on makes for a link (colour materials).</summary>
    public const long MadeInUnity = -1;

    /// <summary>
    /// For a model with colours on one texture sheet: asks the Unity add-on to make one material per colour (the sheet with
    /// a texture offset, plus the normal map), next to the model in a Materials folder. Records them on the link so removing
    /// the asset from the project takes them too. Returns the number of materials asked for (0 if not a colour model).
    /// </summary>
    public static int QueueColourMaterials(string project, ProjectManifest m, ProjectLink link, AssetGroup g, Catalogue cat)
    {
        if (g.Colours is not { Count: > 0 } colours) return 0;
        var byId = cat.Assets.GroupBy(a => a.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(x => x.Key, x => x.First(), StringComparer.OrdinalIgnoreCase);
        var copies = link.Copies.Where(c => c.Size != MadeInUnity && !c.Rel.EndsWith(".meta", StringComparison.OrdinalIgnoreCase) && c.SourceId != null).ToList();
        var main = copies.FirstOrDefault(c => c.SourceId!.Equals(g.MainId, StringComparison.OrdinalIgnoreCase));
        // What a texture is: as recorded at import (a .blend's maps can be found by how they look), else by its name.
        Preview.MapKind KindOf(AssetRecord a) =>
            g.MapKinds?.TryGetValue(a.Id, out var k) == true && Enum.TryParse<Preview.MapKind>(k, out var kind) ? kind : Preview.TextureGuess.KindOf(a.Name);
        string? Find(Preview.MapKind kind) => copies.FirstOrDefault(c => byId.TryGetValue(c.SourceId!, out var a) && a.Kind == AssetKind.Texture
            && KindOf(a) == kind)?.Rel;
        var texture = Find(Preview.MapKind.Colour);
        if (main == null || texture == null) return 0;
        var dir = Path.GetDirectoryName(main.Rel)!.Replace('\\', '/');
        if (dir.EndsWith("/Models", StringComparison.OrdinalIgnoreCase)) dir = dir[..^"/Models".Length];
        var wanted = colours.Where(c => link.Colours == null || link.Colours.Contains(c.Name)).ToList();
        var name = OrganisePlanner.Safe(g.Name);
        var mats = wanted.Select(c => new UnityMaterialRequest { Path = $"{dir}/Materials/{name} - {OrganisePlanner.Safe(c.Name)}.mat", OffsetX = (float)c.U, OffsetY = (float)c.V }).ToList();
        foreach (var mat in mats)
            if (!link.Copies.Any(c => c.Rel.Equals(mat.Path, StringComparison.OrdinalIgnoreCase)))
                link.Copies.Add(new ProjectCopy { Rel = mat.Path, Size = MadeInUnity, SourceId = g.MainId });
        Save(project, m);
        UnityExporter.QueueMaterials(project, texture, Find(Preview.MapKind.Normal), mats);
        return mats.Count;
    }

    public static LinkStatus Status(string project, ProjectLink link, bool libraryHasIt, bool checkContents = false)
    {
        var s = new LinkStatus();
        foreach (var c in link.Copies.Where(c => !c.Rel.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)))
        {
            var full = Path.Combine(project, c.Rel);
            if (c.Size == MadeInUnity) { if (File.Exists(full)) s.Present++; continue; } // Unity makes these; not "missing" before it has
            if (!File.Exists(full)) { s.Missing++; continue; }
            s.Present++;
            // Size first; a file touched since it was copied (or with no recorded time) is hashed, so same-length edits show too.
            var fi = new FileInfo(full);
            bool touched = c.WrittenUtc is not { } w || fi.LastWriteTimeUtc != w;
            if (fi.Length != c.Size || ((checkContents || touched) && Edited(project, c))) s.Changed++;
        }
        s.State = !libraryHasIt ? LinkState.NotInLibrary : s.Missing > 0 ? LinkState.MissingInUnity : s.Changed > 0 ? LinkState.ChangedInUnity : LinkState.InUnity;
        return s;
    }

    public static RemovalPlan PlanRemoval(string project, ProjectManifest m, IEnumerable<ProjectLink> links)
    {
        var plan = new RemovalPlan();
        plan.Links.AddRange(links);
        var keep = m.Links.Except(plan.Links).SelectMany(l => l.Copies).Select(c => c.Rel).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in plan.Links.SelectMany(l => l.Copies))
        {
            if (!seen.Add(c.Rel) || c.Rel.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) continue;
            var full = Path.Combine(project, c.Rel);
            if (!File.Exists(full)) continue;
            if (keep.Contains(c.Rel)) { plan.Shared.Add(c.Rel); continue; }
            if (Edited(project, c)) { plan.Edited.Add(c.Rel); continue; }
            plan.ToMove.Add(c.Rel);
            plan.Bytes += new FileInfo(full).Length;
        }
        return plan;
    }

    /// <summary>Unlinks the plan's assets and moves their unedited, unshared copies (with .meta files) out of the Unity
    /// project into &lt;library&gt;/_ToDelete/Removed from &lt;project&gt;/&lt;time&gt;/. Nothing is deleted:
    /// <see cref="PutBack"/> undoes it, and emptying _ToDelete still needs the typed confirmation.</summary>
    public static (int Moved, string Batch, List<string> Problems) Remove(string project, ProjectManifest m, RemovalPlan plan, LibraryPaths quarantineLibrary)
    {
        var problems = new List<string>();
        var batch = Path.Combine(quarantineLibrary.ToDeleteDir, "Removed from " + OrganisePlanner.Safe(LibraryEntry.DefaultName(project)), DateTime.Now.ToString("yyyy-MM-dd HHmmss"));
        var log = new List<RemovedFile>();
        var assetsDir = Path.Combine(project, "Assets");
        foreach (var rel in plan.ToMove)
        {
            foreach (var r in new[] { rel, rel + ".meta" })
            {
                var from = Path.GetFullPath(Path.Combine(project, r));
                if (!File.Exists(from)) continue;
                if (!PathSafety.IsInside(from, assetsDir)) { problems.Add($"{r}: outside Assets, left alone"); continue; }
                var to = Path.Combine(batch, r.Replace('/', Path.DirectorySeparatorChar));
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Move(from, to);
                    log.Add(new RemovedFile { From = r, To = Path.GetRelativePath(batch, to).Replace('\\', '/') });
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { problems.Add($"{r}: {e.Message}"); }
            }
            // Folders the copies left empty go too (with their .meta), up to Assets.
            var dir = Path.GetDirectoryName(Path.GetFullPath(Path.Combine(project, rel)));
            while (dir != null && PathSafety.IsInside(dir, assetsDir) && !Path.GetFullPath(dir).TrimEnd('/', '\\').Equals(Path.GetFullPath(assetsDir).TrimEnd('/', '\\'), StringComparison.OrdinalIgnoreCase)
                   && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
            {
                try { Directory.Delete(dir); } catch (IOException) { break; }
                var meta = dir + ".meta";
                var r = Path.GetRelativePath(project, meta).Replace('\\', '/');
                if (File.Exists(meta))
                {
                    var to = Path.Combine(batch, r.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Move(meta, to);
                    log.Add(new RemovedFile { From = r, To = r });
                }
                dir = Path.GetDirectoryName(dir);
            }
        }
        foreach (var l in plan.Links) m.Links.Remove(l);
        Save(project, m);
        if (log.Count > 0)
        {
            Directory.CreateDirectory(batch);
            File.WriteAllText(Path.Combine(batch, RemovedLogName), JsonSerializer.Serialize(new RemovedLog { Project = project, Links = plan.Links, Files = log }, Json.Pretty));
        }
        return (log.Count(f => !f.From.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)), batch, problems);
    }

    /// <summary>Undoes a <see cref="Remove"/>: moves the files back (never over a file that's there now) and re-links the assets.</summary>
    public static (int Restored, List<string> Problems) PutBack(string batch)
    {
        var problems = new List<string>();
        var log = JsonSerializer.Deserialize<RemovedLog>(File.ReadAllText(Path.Combine(batch, RemovedLogName)), Json.Options)!;
        int n = 0;
        foreach (var f in log.Files)
        {
            var from = Path.Combine(batch, f.To.Replace('/', Path.DirectorySeparatorChar));
            var to = Path.Combine(log.Project, f.From.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(from)) continue;
            if (File.Exists(to)) { problems.Add($"{f.From}: a file is there now, left it in _ToDelete"); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Move(from, to);
            if (!f.From.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) n++;
        }
        var m = Load(log.Project);
        foreach (var l in log.Links)
            if (!m.Links.Any(x => AppSettings.SamePath(x.Library, l.Library) && x.AssetId == l.AssetId)) m.Links.Add(l);
        Save(log.Project, m);
        File.Move(Path.Combine(batch, RemovedLogName), Path.Combine(batch, RemovedLogName + ".done"));
        return (n, problems);
    }

    public static List<string> RemovalBatches(LibraryPaths lib) =>
        Directory.Exists(lib.ToDeleteDir)
            ? Directory.EnumerateFiles(lib.ToDeleteDir, RemovedLogName, SearchOption.AllDirectories).Select(Path.GetDirectoryName).OfType<string>().OrderDescending().ToList()
            : new List<string>();

    private sealed class RemovedFile { public string From { get; set; } = ""; public string To { get; set; } = ""; }
    private sealed class RemovedLog
    {
        public string Project { get; set; } = "";
        public List<ProjectLink> Links { get; set; } = new();
        public List<RemovedFile> Files { get; set; } = new();
    }
}
