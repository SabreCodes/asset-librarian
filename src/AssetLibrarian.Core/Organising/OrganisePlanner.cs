using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Scanning;

namespace AssetLibrarian.Core.Organising;

public sealed class PlannedMove
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string PackKey { get; set; } = "";
    public bool Include { get; set; } = true;
}

public sealed class OrganisePlan
{
    public List<PlannedMove> Moves { get; } = new();
    public List<(string Path, string Reason)> Skipped { get; } = new();
    public List<string> ArchivesToExtract { get; } = new();
    /// <summary>Licence files going to _Licenses: which pack each one covers (linked when the plan is applied).</summary>
    public List<(string From, string PackKey)> Licences { get; } = new();
}

/// <summary>
/// Proposes a tidy layout. Nothing moves until you apply the plan.
///
///   &lt;Domain&gt;/&lt;Vendor&gt;/&lt;Pack&gt;/&lt;Models|Textures|Materials|Animations|Prefabs|Docs|UnityPackage...&gt;/...
///   e.g. 3D/Synty/POLYGON Pumpkins/Models/SM_Prop_Pumpkin_Lanturn_01.fbx
///        Unity Packages/Synty/POLYGON_Pumpkins_Unity_2022_3_v1_2_1.unitypackage   (every package in one place)
///        Audio/Sonniss/GDC 2024 Game Audio Bundle/BluezoneCorp - Alien Interface/....wav
///
/// Packs stay together (that's how licences work and how Unity packs are laid out), and inside a pack files go
/// in the same type folders a Unity project uses, so exporting to Assets/ThirdParty/&lt;Vendor&gt;/&lt;Pack&gt;/ is a straight copy.
/// </summary>
public static class OrganisePlanner
{
    public static OrganisePlan Plan(Catalogue cat, LibraryPaths paths, IReadOnlyCollection<string>? onlyPacks = null)
    {
        var plan = new OrganisePlan();
        var packs = cat.PackIndex();
        // Source files and their .unitypackage should land in the same folder even if their contents suggested
        // different domains: use the package's domain for the whole group.
        foreach (var grp in packs.Values.Where(p => !p.UserEdited).GroupBy(p => (p.Vendor, PackDetector.MatchKey(p.Name))))
        {
            var lead = grp.FirstOrDefault(p => p.SourceType == "UnityPackage") ?? grp.First();
            foreach (var p in grp) p.Domain = lead.Domain;
        }
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var loose = cat.Assets.Where(a => !a.IsInContainer).ToList();
        foreach (var a in loose) taken.Add(a.Path);

        foreach (var a in loose.OrderBy(a => a.Path, StringComparer.OrdinalIgnoreCase))
        {
            if (onlyPacks != null && !onlyPacks.Contains(a.PackKey)) continue;
            var top = a.Path.Split('/')[0];
            if (top.Equals(PackDetector.ToDeleteFolder, StringComparison.OrdinalIgnoreCase)) continue;
            if (top.Equals(PackDetector.ArchivesFolder, StringComparison.OrdinalIgnoreCase)) continue;
            if (a.Kind == AssetKind.Archive) { plan.ArchivesToExtract.Add(a.Path); continue; }
            if (!packs.TryGetValue(a.PackKey, out var pack)) { plan.Skipped.Add((a.Path, "no pack info, rescan first")); continue; }

            // Licences all go to one _Licenses folder; the pack keeps a link to its licence instead of a copy.
            if (LicenceStore.IsLicenceName(a.Name) && a.Kind is AssetKind.Document or AssetKind.Other)
            {
                var lic = $"{PackDetector.LicensesFolder}/{Safe(pack.Name)} - {Safe(a.Name)}";
                for (int n = 2; taken.Contains(lic) || File.Exists(paths.Full(lic)); n++)
                    lic = $"{PackDetector.LicensesFolder}/{Safe(pack.Name)} - {Safe(System.IO.Path.GetFileNameWithoutExtension(a.Name))} ({n}){System.IO.Path.GetExtension(a.Name)}";
                taken.Add(lic);
                plan.Moves.Add(new PlannedMove { From = a.Path, To = lic, PackKey = a.PackKey });
                plan.Licences.Add((a.Path, a.PackKey));
                continue;
            }

            var to = Destination(a, pack);
            if (to.Equals(a.Path, StringComparison.Ordinal)) continue; // already in place
            if (to.Equals(a.Path, StringComparison.OrdinalIgnoreCase))
            {
                plan.Skipped.Add((a.Path, "only the letter case differs, left alone"));
                continue;
            }
            if (taken.Contains(to))
            {
                // Two files would land on the same name: keep the original sub-folders to tell them apart.
                var alt = Destination(a, pack, keepAllFolders: true);
                if (taken.Contains(alt)) { plan.Skipped.Add((a.Path, $"another file already goes to {to}")); continue; }
                to = alt;
            }
            if (File.Exists(paths.Full(to))) { plan.Skipped.Add((a.Path, $"{to} already exists on disk")); continue; }
            taken.Add(to);
            plan.Moves.Add(new PlannedMove { From = a.Path, To = to, PackKey = a.PackKey });
        }
        return plan;
    }

    public static string PackFolder(PackInfo pack) =>
        $"{Safe(pack.Domain)}/{Safe(pack.Vendor)}/{Safe(pack.Name)}";

    internal static string Destination(AssetRecord a, PackInfo pack, bool keepAllFolders = false)
    {
        var baseDir = PackFolder(pack);
        // All .unitypackage files sit together so they're easy to find and import into Unity one after another.
        if (a.Kind == AssetKind.UnityPackage) return $"{PackDetector.UnityPackagesFolder}/{Safe(pack.Vendor)}/{Safe(a.Name)}";

        // Path inside the pack.
        string inner;
        if (a.PackKey.Equals(a.Path, StringComparison.OrdinalIgnoreCase)) inner = a.Name;
        else inner = a.Path.Length > a.PackKey.Length + 1 && a.Path.StartsWith(a.PackKey + "/", StringComparison.OrdinalIgnoreCase)
            ? a.Path[(a.PackKey.Length + 1)..]
            : a.Name;

        var segs = inner.Split('/').ToList();
        var file = segs[^1];
        var dirs = segs.Take(segs.Count - 1)
            .Where(d => keepAllFolders || !IsNoise(d, pack))
            .Select(Safe)
            .ToList();

        bool audioPack = pack.Domain == "Audio" && a.Kind == AssetKind.Audio;
        var typeFolder = audioPack ? null : Classifier.TypeFolder(a.Kind);
        // Don't nest "Models/Models".
        if (typeFolder != null && dirs.Count > 0 && dirs[0].Equals(typeFolder, StringComparison.OrdinalIgnoreCase)) dirs.RemoveAt(0);

        var parts = new List<string> { baseDir };
        if (typeFolder != null) parts.Add(typeFolder);
        parts.AddRange(dirs);
        parts.Add(Safe(file));
        return string.Join('/', parts);
    }

    private static bool IsNoise(string dir, PackInfo pack)
    {
        if (Classifier.NoiseFolders.Contains(dir)) return true;
        var key = PackDetector.MatchKey(PackDetector.NiceName(dir));
        return key.Length > 0 && key == PackDetector.MatchKey(pack.Name);
    }

    /// <summary>Makes a name safe for Windows folders.</summary>
    public static string Safe(string name)
    {
        var bad = new HashSet<char>("<>:\"/\\|?*");
        var chars = name.Select(c => bad.Contains(c) || c < 32 ? '_' : c).ToArray();
        var s = new string(chars).Trim().TrimEnd('.');
        return s.Length == 0 ? "_" : s;
    }

    /// <summary>Applies the ticked moves. Each move is journalled first and can be undone as one batch.</summary>
    public static (int Moved, List<MoveFailure> Failures, string Batch) Apply(OrganisePlan plan, Catalogue cat, LibraryPaths paths,
        IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
    {
        var ops = new FileOps(paths);
        var batch = ops.NewBatch();
        var failures = new List<MoveFailure>();
        int moved = 0, i = 0;
        var moves = plan.Moves.Where(m => m.Include).ToList();
        var touchedDirs = new List<string>();
        // Link each licence to its pack's files before anything moves; the links follow the moves.
        var packIndex = cat.PackIndex();
        var licenceFiles = plan.Licences.Select(l => l.From).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (from, packKey) in plan.Licences.Where(l => moves.Any(m => m.From == l.From)))
        {
            var pack = packIndex.GetValueOrDefault(packKey);
            var members = cat.Assets.Where(x => !x.IsInContainer && x.PackKey.Equals(packKey, StringComparison.OrdinalIgnoreCase) && !licenceFiles.Contains(x.Path)).Select(x => x.Path);
            LicenceStore.Link(cat, from, pack is { Licence: not "Unknown" } ? pack.Licence : "See licence file", pack?.Vendor is { } v && v != "Unknown" ? v : null, members);
        }
        foreach (var m in moves)
        {
            if (ct.IsCancellationRequested) break; // stop cleanly between files; finished moves stay journalled
            progress?.Report(new ScanProgress("Moving", ++i, moves.Count, m.From));
            try
            {
                var err = ops.Move(m.From, m.To, batch, "Organise", cat);
                if (err != null) failures.Add(new MoveFailure { From = m.From, To = m.To, Reason = err });
                else { moved++; touchedDirs.Add(System.IO.Path.GetDirectoryName(m.From.Replace('/', System.IO.Path.DirectorySeparatorChar))?.Replace('\\', '/') ?? ""); }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failures.Add(new MoveFailure { From = m.From, To = m.To, Reason = ex.Message });
            }
        }
        ops.RemoveEmptyFolders(touchedDirs.Where(d => d.Length > 0));
        cat.RekeyPacks();
        return (moved, failures, batch);
    }
}
