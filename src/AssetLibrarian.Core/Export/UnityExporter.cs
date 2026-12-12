using System.Text.Json;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using AssetLibrarian.Core.Projects;
using AssetLibrarian.Core.Scanning;
using SharpCompress.Archives;

namespace AssetLibrarian.Core.Export;

public sealed class ExportReport
{
    public List<string> Written { get; } = new();
    public List<string> Skipped { get; } = new();
    public List<string> Errors { get; } = new();
    /// <summary>.unitypackage files to open with Windows (which hands them to the open Unity editor's import window),
    /// used when the Unity add-on isn't installed.</summary>
    public List<string> PackagesToOpen { get; } = new();
    /// <summary>Every file that is now in the project for these assets: written now, or already there (left alone).</summary>
    public List<PlacedFile> Placed { get; } = new();
}

public sealed record PlacedFile(string Rel, bool Written, string? SourceId);

/// <summary>A request the Unity companion add-on picks up from &lt;Project&gt;/Library/AssetLibrarianInbox/.</summary>
public sealed class UnityInboxRequest
{
    /// <summary>"refresh" (re-import what we copied and select it) or "importPackage" (open Unity's package import dialog).</summary>
    public string Type { get; set; } = "refresh";
    public string? PackagePath { get; set; }
    public bool Interactive { get; set; } = true;
    public List<string> SelectPaths { get; set; } = new();
    /// <summary>"materials": the colour texture sheet and normal map (project paths) and one material per colour.</summary>
    public string? Texture { get; set; }
    public string? NormalMap { get; set; }
    public List<UnityMaterialRequest>? Materials { get; set; }
    public DateTime Created { get; set; } = DateTime.Now;
}

/// <summary>One material the Unity add-on makes: the texture sheet shifted by Offset (Tiling 1,1). Never overwrites.</summary>
public sealed class UnityMaterialRequest
{
    public string Path { get; set; } = "";
    public float OffsetX { get; set; }
    public float OffsetY { get; set; }
}

/// <summary>
/// Copies assets into a Unity project, never overwriting anything already there.
///  - Loose files go to Assets/ThirdParty/&lt;Vendor&gt;/&lt;Pack&gt;/&lt;Models|Textures|...&gt;/ (same layout as the organised library).
///  - Assets from a .unitypackage are written with their .meta files at the package's own paths (e.g. Assets/Synty/...),
///    exactly as Unity's importer would. Keeping the original paths matters: Synty packs share content
///    (PolygonGeneric) with the same GUIDs, and the same GUID in two places breaks Unity references.
/// </summary>
public static class UnityExporter
{
    public static bool IsUnityProject(string dir) =>
        Directory.Exists(Path.Combine(dir, "Assets")) && Directory.Exists(Path.Combine(dir, "ProjectSettings"));

    public const string CompanionRelPath = "Assets/Plugins/AssetLibrarian/Editor/AssetLibrarianInbox.cs";

    public static bool HasCompanion(string project) =>
        File.Exists(Path.Combine(project, CompanionRelPath.Replace('/', Path.DirectorySeparatorChar)));

    /// <summary>
    /// Forgiving project picker: accepts the project folder itself, its Assets folder, or a folder (such as a
    /// GitHub repo folder) with exactly one Unity project one or two levels down. Returns null if none or several.
    /// </summary>
    public static string? FindProjectNear(string folder)
    {
        var dir = Path.GetFullPath(folder).TrimEnd('\\', '/');
        if (IsUnityProject(dir)) return dir;
        var parent = Path.GetDirectoryName(dir);
        if (parent != null && IsUnityProject(parent)) return parent; // picked Assets/ or ProjectSettings/
        var found = new List<string>();
        try
        {
            foreach (var child in Directory.EnumerateDirectories(dir))
            {
                if (IsUnityProject(child)) { found.Add(child); continue; }
                try { found.AddRange(Directory.EnumerateDirectories(child).Where(IsUnityProject)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return found.Count == 1 ? found[0] : null;
    }

    public static string InboxDir(string project) => Path.Combine(project, "Library", "AssetLibrarianInbox");

    public static string TargetFor(AssetRecord a, PackInfo? pack, string exportBase)
    {
        var vendor = OrganisePlanner.Safe(pack?.Vendor ?? "Unknown");
        var name = OrganisePlanner.Safe(pack?.Name ?? PackDetector.NiceName(a.PackKey));
        return $"{exportBase.TrimEnd('/')}/{vendor}/{name}/{Classifier.TypeFolder(a.Kind)}/{OrganisePlanner.Safe(a.Name)}";
    }

    public static ExportReport Export(IReadOnlyCollection<AssetRecord> assets, Catalogue cat, LibraryPaths paths, string project,
        string exportBase = "Assets/ThirdParty", IProgress<ScanProgress>? progress = null, CancellationToken ct = default, bool requestRefresh = true,
        ProjectApp app = ProjectApp.Unity)
    {
        if (app == ProjectApp.Unity && !IsUnityProject(project)) throw new InvalidOperationException("That folder isn't a Unity project (it needs Assets and ProjectSettings folders).");
        if (app != ProjectApp.Unity && !ProjectApps.IsProject(app, project)) throw new InvalidOperationException($"Can't find the {ProjectApps.Info(app).Name} project at {project}.");
        var unity = app == ProjectApp.Unity;
        var report = new ExportReport();
        var packs = cat.PackIndex();
        // Other apps get a flat Vendor/Pack/Type layout, so two files with the same name from different folders of a pack
        // would land on one path: those get their folder added to the name (always the same way, so Put back finds them).
        var unique = unity ? null : ProjectApps.UniqueTargets(assets.Where(a => ProjectApps.Accepts(app, a)), app, packs);
        string Target(AssetRecord a) => unique?.GetValueOrDefault(a.Id) ?? ProjectApps.TargetFor(app, a, packs.GetValueOrDefault(a.PackKey), exportBase);
        int i = 0;

        // Loose files.
        foreach (var a in assets.Where(a => !a.IsInContainer))
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new ScanProgress("Copying", ++i, assets.Count, a.Path));
            if (!ProjectApps.Accepts(app, a)) { report.Skipped.Add($"{a.Path} (not used by {ProjectApps.Info(app).Name})"); continue; }
            if (a.Kind is AssetKind.UnityPackage)
            {
                if (HasCompanion(project))
                {
                    QueuePackageImport(project, paths.Full(a.Path));
                    report.Written.Add($"(asked Unity to import {a.Name})");
                }
                else report.PackagesToOpen.Add(paths.Full(a.Path));
                continue;
            }
            if (a.Kind is AssetKind.Archive) { report.Skipped.Add($"{a.Path} (extract the zip first)"); continue; }
            var rel = Target(a);
            CopyNoOverwrite(paths.Full(a.Path), Path.Combine(project, rel), rel, report, sourceId: a.Id);
            var meta = paths.Full(a.Path) + ".meta";
            if (unity && File.Exists(meta)) CopyNoOverwrite(meta, Path.Combine(project, rel + ".meta"), rel + ".meta", report, quiet: true, sourceId: a.Id);
        }

        // Entries inside .unitypackages: one pass per package.
        foreach (var g in assets.Where(a => a.UnityGuid != null).GroupBy(a => a.Path))
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new ScanProgress("Unpacking from " + Path.GetFileName(g.Key), i += g.Count(), assets.Count, g.Key));
            if (!unity)
            {
                // Other apps: plain files (no .meta) in the Vendor/Pack/Type layout, each tracked by the asset it came from.
                try
                {
                    var wanted = g.Where(a => ProjectApps.Accepts(app, a)).GroupBy(a => a.UnityGuid!, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(x => x.Key, x => x.First(), StringComparer.OrdinalIgnoreCase);
                    foreach (var a in g.Where(a => !ProjectApps.Accepts(app, a))) report.Skipped.Add($"{a.InnerPath ?? a.Name} (not used by {ProjectApps.Info(app).Name})");
                    var rels = wanted.ToDictionary(kv => kv.Key, kv => Target(kv.Value), StringComparer.OrdinalIgnoreCase);
                    var res = UnityPackageReader.ExtractPlain(paths.Full(g.Key), rels, project, ct);
                    var byRel = wanted.GroupBy(kv => rels[kv.Key], StringComparer.OrdinalIgnoreCase).ToDictionary(x => x.Key, x => x.First().Value.Id, StringComparer.OrdinalIgnoreCase);
                    report.Written.AddRange(res.Written);
                    report.Skipped.AddRange(res.Skipped.Select(s => s + " (already in project)"));
                    report.Placed.AddRange(res.Written.Select(w => new PlacedFile(w, true, byRel.GetValueOrDefault(w))));
                    report.Placed.AddRange(res.Skipped.Select(w => new PlacedFile(w, false, byRel.GetValueOrDefault(w))));
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException)
                {
                    report.Errors.Add($"{g.Key}: {ex.Message}");
                }
                continue;
            }
            try
            {
                var res = UnityPackageReader.Extract(paths.Full(g.Key), g.Select(a => a.UnityGuid!).ToHashSet(StringComparer.OrdinalIgnoreCase), project, null, ct);
                // Each file knows the library entry it came from (by its path in the package), so deleting the pack finds them.
                var byInner = g.Where(a => a.InnerPath != null).GroupBy(a => a.InnerPath!, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(x => x.Key, x => x.First().Id, StringComparer.OrdinalIgnoreCase);
                report.Written.AddRange(res.Written);
                report.Skipped.AddRange(res.Skipped.Select(s => s + " (already in project)"));
                report.Placed.AddRange(res.Written.Select(w => new PlacedFile(w, true, byInner.GetValueOrDefault(w))));
                report.Placed.AddRange(res.Skipped.Select(w => new PlacedFile(w, false, byInner.GetValueOrDefault(w))));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException)
            {
                report.Errors.Add($"{g.Key}: {ex.Message}");
            }
        }

        // Entries inside zips.
        foreach (var g in assets.Where(a => a.IsInContainer && a.UnityGuid == null).GroupBy(a => a.Path))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var archive = ArchiveFactory.OpenArchive(paths.Full(g.Key));
                var wanted = g.GroupBy(a => a.InnerPath!, StringComparer.OrdinalIgnoreCase).ToDictionary(x => x.Key, x => x.First(), StringComparer.OrdinalIgnoreCase);
                foreach (var e in archive.Entries.Where(e => !e.IsDirectory && e.Key != null))
                {
                    if (!wanted.TryGetValue(e.Key!.Replace('\\', '/'), out var a)) continue;
                    if (!ProjectApps.Accepts(app, a)) { report.Skipped.Add($"{a.InnerPath} (not used by {ProjectApps.Info(app).Name})"); continue; }
                    var rel = Target(a);
                    var dest = Path.Combine(project, rel);
                    if (File.Exists(dest)) { report.Skipped.Add(rel + " (already in project)"); report.Placed.Add(new PlacedFile(rel, false, a.Id)); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    using var src = e.OpenEntryStream();
                    using var outFs = new FileStream(dest, FileMode.CreateNew);
                    src.CopyTo(outFs);
                    report.Written.Add(rel);
                    report.Placed.Add(new PlacedFile(rel, true, a.Id));
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or SharpCompress.Common.ArchiveException)
            {
                report.Errors.Add($"{g.Key}: {ex.Message}");
            }
        }

        if (unity && requestRefresh && report.Written.Count > 0)
            WriteInbox(project, new UnityInboxRequest { Type = "refresh", SelectPaths = report.Written.Where(w => w.StartsWith("Assets/") && !w.EndsWith(".meta")).Take(200).ToList() });
        return report;
    }

    /// <summary>Asks the Unity add-on (if installed) to import what was copied and select it.</summary>
    public static void RequestRefresh(string project, IEnumerable<string> written)
    {
        var sel = written.Where(w => w.StartsWith("Assets/") && !w.EndsWith(".meta")).Take(200).ToList();
        if (sel.Count > 0) WriteInbox(project, new UnityInboxRequest { Type = "refresh", SelectPaths = sel });
    }

    public static void QueuePackageImport(string project, string packageFullPath, bool interactive = true) =>
        WriteInbox(project, new UnityInboxRequest { Type = "importPackage", PackagePath = packageFullPath, Interactive = interactive });

    public static void QueueMaterials(string project, string texture, string? normalMap, List<UnityMaterialRequest> materials) =>
        WriteInbox(project, new UnityInboxRequest { Type = "materials", Texture = texture, NormalMap = normalMap, Materials = materials });

    private static void WriteInbox(string project, UnityInboxRequest req)
    {
        var dir = InboxDir(project);
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.json");
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(req, Json.Pretty));
        File.Move(file + ".tmp", file);
    }

    private static void CopyNoOverwrite(string src, string dest, string rel, ExportReport report, bool quiet = false, string? sourceId = null)
    {
        if (File.Exists(dest)) { if (!quiet) report.Skipped.Add(rel + " (already in project)"); report.Placed.Add(new PlacedFile(rel, false, sourceId)); return; }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(src, dest, overwrite: false);
            report.Placed.Add(new PlacedFile(rel, true, sourceId));
            if (!quiet) report.Written.Add(rel);
        }
        catch (IOException ex) { report.Errors.Add($"{rel}: {ex.Message}"); }
    }
}
