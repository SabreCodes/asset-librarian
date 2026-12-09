using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using AssetLibrarian.Core.Scanning;

namespace AssetLibrarian.Core.Import;

/// <summary>
/// "Import downloads": picks the Synty files out of a downloads folder, groups them by pack
/// (POLYGON_Xmas_Unity_2022_3_v1_2_1.unitypackage, POLYGON_Xmas_SourceFiles_v2.zip and POLYGON_Xmas_ICON.png all
/// become "POLYGON Xmas"), and packs each group into "~ TO SORT ~/Synty - &lt;Pack&gt;.zip" with the licence note.
/// Files that don't look like Synty downloads are left alone. Moves are journalled and undoable; nothing is deleted.
/// </summary>
public static class SyntyImport
{
    public const string TargetFolder = "~ TO SORT ~";
    public const string LicenceFileName = "Synty licence.txt";
    public const string RequiresGenericFileName = "Requires POLYGON Generic.txt";
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase) { ".zip", ".unitypackage", ".png", ".jpg", ".jpeg", ".rar", ".7z" };

    /// <summary>The pack a downloaded file belongs to, or null if it doesn't look like a Synty download.</summary>
    public static string? PackNameFor(string fileName)
    {
        if (!Extensions.Contains(Path.GetExtension(fileName))) return null;
        var stem = Path.GetFileNameWithoutExtension(fileName);
        stem = Regex.Replace(stem, @"\s*\(\d+\)$", "");                                   // browser's "file (1).zip"
        stem = Regex.Replace(stem, @"(?:^|[ _-])icon(?=$|[ _-])", "", RegexOptions.IgnoreCase).Trim(' ', '_', '-');
        if (stem.Length == 0) return null;
        var nice = PackDetector.NiceName(stem);
        if (PackDetector.GuessVendor(nice, Array.Empty<string>(), null).Vendor != "Synty") return null;
        nice = Regex.Replace(nice, @"^synty\s*-\s*", "", RegexOptions.IgnoreCase).Trim(); // "Synty - POLYGON Xmas.zip" from the download script
        return nice.Length == 0 ? null : nice;
    }

    /// <summary>Where the loose originals go once they are safely inside their pack zip: the app's _ToDelete quarantine,
    /// which is only ever emptied after you type DELETE.</summary>
    public const string OriginalsFolder = PackDetector.ToDeleteFolder + "/Imported downloads";

    public sealed class ImportPlan
    {
        public OrganisePlan Plan { get; } = new();
        /// <summary>Library-relative pack zips the app will build, e.g. "~ TO SORT ~/Synty - POLYGON Xmas.zip".</summary>
        public HashSet<string> PackZips { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Ignored { get; } = new();
    }

    public static string ZipRelFor(string pack) => $"{TargetFolder}/Synty - {OrganisePlanner.Safe(pack)}.zip";

    public static ImportPlan Plan(string downloadsDir, LibraryPaths paths)
    {
        var r = new ImportPlan();
        var files = Directory.EnumerateFiles(downloadsDir).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        var groups = new Dictionary<string, List<(string Full, string Pack)>>();
        foreach (var f in files)
        {
            var pack = PackNameFor(Path.GetFileName(f));
            if (pack == null) { r.Ignored.Add(Path.GetFileName(f)); continue; }
            var key = PackDetector.MatchKey(pack);
            if (!groups.TryGetValue(key, out var g)) groups[key] = g = new();
            g.Add((f, pack));
        }
        foreach (var g in groups.Values)
        {
            // Name the pack after a real download (icons often have shorter names).
            var name = OrganisePlanner.Safe(g.FirstOrDefault(x => !IsImage(x.Full)).Pack ?? g[0].Pack);
            var zipRel = ZipRelFor(name);
            bool zipExists = File.Exists(paths.Full(zipRel));
            foreach (var (full, _) in g)
            {
                if (IsPackZip(full))
                {
                    // Already a finished pack zip (licence inside): it goes into ~ TO SORT ~ as it is.
                    var to = $"{TargetFolder}/{OrganisePlanner.Safe(Path.GetFileName(full))}";
                    if (File.Exists(paths.Full(to))) { r.Plan.Skipped.Add((full, $"{to} already exists in the library")); continue; }
                    r.Plan.Moves.Add(new PlannedMove { From = full, To = to, PackKey = to });
                    continue;
                }
                // Loose download: it is packed into the pack zip, then the original moves to the quarantine.
                if (zipExists) { r.Plan.Skipped.Add((full, $"{zipRel} already exists in the library")); continue; }
                var orig = $"{OriginalsFolder}/{name}/{OrganisePlanner.Safe(Path.GetFileName(full))}";
                if (File.Exists(paths.Full(orig))) { r.Plan.Skipped.Add((full, $"{orig} already exists")); continue; }
                r.Plan.Moves.Add(new PlannedMove { From = full, To = orig, PackKey = zipRel });
                r.PackZips.Add(zipRel);
            }
        }
        return r;
    }

    /// <summary>A zip whose top level has "Synty licence.txt" (made by this import or a download script).</summary>
    internal static bool IsPackZip(string file)
    {
        if (!file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            using var z = ZipFile.OpenRead(file);
            return z.Entries.Any(e => e.FullName.Equals(LicenceFileName, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return false; }
    }

    private static bool IsImage(string f) => Path.GetExtension(f).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg";

    /// <summary>
    /// For each pack: builds "~ TO SORT ~/Synty - &lt;pack&gt;.zip" from the ticked downloads plus "Synty licence.txt"
    /// (and "Requires POLYGON Generic.txt" when its Unity package uses PolygonGeneric), checks the zip reads back with
    /// every file at the right size, and only then moves the originals out of Downloads into _ToDelete/Imported downloads/.
    /// If a zip can't be built, that pack's originals stay where they are. Finished pack zips are just moved.
    /// Moves are one undoable batch; nothing is deleted, and the downloads folder itself is never removed.
    /// </summary>
    public static (int Moved, List<MoveFailure> Failures) Apply(ImportPlan ip, LibraryPaths paths, DateTime now)
    {
        var ops = new FileOps(paths);
        var batch = ops.NewBatch();
        var failures = new List<MoveFailure>();
        int moved = 0;
        foreach (var group in ip.Plan.Moves.Where(m => m.Include).GroupBy(m => m.PackKey, StringComparer.OrdinalIgnoreCase))
        {
            var items = group.ToList();
            if (ip.PackZips.Contains(group.Key))
            {
                var err = BuildPackZip(paths.Full(group.Key), items.Select(m => m.From).ToList(), now);
                if (err != null)
                {
                    failures.AddRange(items.Select(m => new MoveFailure { From = m.From, To = group.Key, Reason = err }));
                    continue;
                }
            }
            foreach (var m in items)
            {
                try
                {
                    var err = ops.Move(m.From, m.To, batch, "Import downloads");
                    if (err != null) failures.Add(new MoveFailure { From = m.From, To = m.To, Reason = err }); else moved++;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    failures.Add(new MoveFailure { From = m.From, To = m.To, Reason = e.Message });
                }
            }
        }
        return (moved, failures);
    }

    /// <summary>Writes the pack zip (no recompression: the files are already compressed). Returns an error or null.</summary>
    internal static string? BuildPackZip(string zipFull, IReadOnlyList<string> files, DateTime now)
    {
        var pack = Regex.Replace(Path.GetFileNameWithoutExtension(zipFull), @"^Synty - ", "");
        var partial = zipFull + ".partial";
        try
        {
            if (File.Exists(zipFull)) return $"{Path.GetFileName(zipFull)} already exists";
            Directory.CreateDirectory(Path.GetDirectoryName(zipFull)!);
            if (File.Exists(partial)) return $"{Path.GetFileName(partial)} is left over from an earlier try; move it out of the way first";
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var expected = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            using (var z = ZipFile.Open(partial, ZipArchiveMode.Create))
            {
                foreach (var f in files)
                {
                    var n = Path.GetFileName(f);
                    if (!names.Add(n)) continue;
                    z.CreateEntryFromFile(f, n, CompressionLevel.NoCompression);
                    expected[n] = new FileInfo(f).Length;
                }
                AddText(z, LicenceFileName, LicenceText(pack, now));
                if (!pack.Contains("Generic", StringComparison.OrdinalIgnoreCase) &&
                    files.Any(f => f.EndsWith(".unitypackage", StringComparison.OrdinalIgnoreCase) && UsesGeneric(f)))
                    AddText(z, RequiresGenericFileName, "This pack's Unity package includes Synty's shared POLYGON Generic content " +
                        "(Assets/Synty/PolygonGeneric).\r\nTo edit its source files you also need the POLYGON_Generic SourceFiles download, " +
                        "kept as its own pack: \"Synty - POLYGON Generic.zip\".\r\n");
            }
            using (var check = ZipFile.OpenRead(partial))
                foreach (var (n, len) in expected)
                    if (check.GetEntry(n)?.Length != len) throw new InvalidDataException($"{n} didn't read back correctly from the zip");
            File.Move(partial, zipFull);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // Our own half-written file, never one of the user's: safe to clear so the next try can start fresh.
            try { if (File.Exists(partial)) File.Delete(partial); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            return $"Couldn't build {Path.GetFileName(zipFull)}: {e.Message}";
        }
    }

    private static void AddText(ZipArchive z, string name, string text)
    {
        using var w = new StreamWriter(z.CreateEntry(name).Open(), new UTF8Encoding(false));
        w.Write(text);
    }

    /// <summary>True if the .unitypackage contains PolygonGeneric content (only reads the file list).</summary>
    internal static bool UsesGeneric(string pkg)
    {
        try
        {
            return UnityPackageReader.PathNames(pkg).Any(p => p.Contains("/PolygonGeneric/", StringComparison.OrdinalIgnoreCase)
                                                            || p.Contains("/POLYGON_Generic", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or FormatException) { return false; }
    }

    public static string LicenceText(string pack, DateTime downloaded) => $"""
        Asset Librarian licence: Synty One Time Purchase Licence (As at 9 July 2026)
        Asset Librarian vendor: Synty

        {pack}: Synty licence
        ====================

        Downloaded: {downloaded:yyyy-MM-dd} (packed by Asset Librarian on import)

        Licence:  Synty "One Time Purchase Licence" (EULA), version "As at 9 July 2026"
        Full text (authoritative): https://syntystore.com/pages/one-time-purchase-licence
        Overview: https://syntystore.com/pages/licences-overview
        Version history: https://syntystore.com/pages/eula-versions-history

        Synty's overview says free downloads are covered by this same licence. These assets are NOT CC0.

        Plain-English summary (not legal advice; the linked text is what counts):
        - OK: use in games and other products under your direct control, including commercial ones, and in
          promotional material for them. You may adapt the assets for that.
        - Not OK: sharing or reselling the assets on their own (for example as stock art), claiming you made them,
          or using Synty's name or logo beyond what the licence allows.
        - Source files: must not be shared outside your team.
        - Generative AI: don't use the assets as data for, or to develop, generative AI (including machine learning),
          and don't upload the source files or models to third-party services to generate 3D models (e.g. Meshy).
        - Also excluded: NFTs/blockchain, and metaverse or game-creation-software products.
        - Team size: one licence covers 5 seats.
        - Governing law: New Zealand.

        Always check the link above before relying on this summary; Synty can update their licence.
        """.Replace("\n", "\r\n");
}
