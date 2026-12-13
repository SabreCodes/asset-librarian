using System.Text;
using System.Text.RegularExpressions;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using AssetLibrarian.Core.Scanning;
using SharpCompress.Archives;

namespace AssetLibrarian.Core.Import;

public enum EntryRole { Asset, Licence, Junk, Link, Source }

/// <summary>One file inside an archive being imported.</summary>
public sealed class ReviewEntry
{
    /// <summary>Path inside the archive (forward slashes, as stored).</summary>
    public string Path { get; init; } = "";
    /// <summary>Path inside the pack, with a shared top folder removed.</summary>
    public string Inner { get; init; } = "";
    public long Size { get; init; }
    public AssetKind Kind { get; init; }
    public EntryRole Role { get; init; }
    public bool Include { get; set; }
    public string Name => System.IO.Path.GetFileName(Path);
}

public enum SourceChoice { NotAsked, KeepInSourceFolder, Discard }

/// <summary>A model group decided before the import (e.g. on the .blend grouping screen), by paths inside the archive.</summary>
public sealed class PlannedGroup
{
    public string Name { get; set; } = "";
    public string Main { get; set; } = "";
    public List<string> Related { get; set; } = new();
    /// <summary>Alternative textures (name, paths inside the archive).</summary>
    public List<(string Name, List<string> Files)> Variants { get; set; } = new();
    /// <summary>Colours on one texture sheet (the mesh was exported on the sheet's first square).</summary>
    public List<AtlasColour>? Colours { get; set; }
    /// <summary>Maps (normal, specular...) by path inside the archive, when known for sure.</summary>
    public Dictionary<string, string>? MapKinds { get; set; }
}

/// <summary>
/// Everything the import review shows for one archive, plus the choices made on it.
/// Nothing on disk changes until <see cref="PackImporter.Apply"/>.
/// </summary>
public sealed class PackReview
{
    public string SourcePath { get; init; } = "";
    public long SourceBytes { get; set; }
    public List<ReviewEntry> Entries { get; } = new();
    public string Name { get; set; } = "";
    public string Vendor { get; set; } = "Unknown";
    public string Domain { get; set; } = "Mixed";
    public List<string> Tags { get; set; } = new();
    /// <summary>Licence label found or chosen, e.g. "Synty EULA".</summary>
    public string Licence { get; set; } = "Unknown";

    // Licence: one of these must be set before the pack can be imported.
    /// <summary>A licence file inside the archive (its Path), used if it's ticked.</summary>
    public string? LicenceEntry { get; set; }
    public string? LicenceText { get; set; }
    /// <summary>A licence file picked from the PC (copied, the original stays put).</summary>
    public string? LicenceFromFile { get; set; }
    /// <summary>A licence confirmed by hand: the app writes the licence file.</summary>
    public bool LicenceConfirmed { get; set; }
    public string? LicenceNotes { get; set; }
    /// <summary>
    /// A licence file copied from another pack in the same import (its bytes, read when the settings were copied).
    /// It only counts once <see cref="LicenceConfirmed"/> is ticked for this pack: a copied licence is never confirmed for you.
    /// </summary>
    public byte[]? CopiedLicence { get; set; }
    /// <summary>File name of <see cref="CopiedLicence"/>, e.g. "License.txt".</summary>
    public string? CopiedLicenceName { get; set; }
    /// <summary>The pack a licence was copied from (a file or a chosen licence), or null when it wasn't copied.</summary>
    public string? LicenceCopiedFrom { get; set; }
    /// <summary>The tags the app suggested when the pack was read (copying tags to other packs leaves these out: they describe this pack).</summary>
    public List<string>? SuggestedTags { get; set; }
    /// <summary>The model format chosen with "Only .fbx" and the like, so it can be copied to other packs.</summary>
    public string? OnlyFormat { get; set; }

    /// <summary>What the pack's readme / text files say about licence, author and source site (suggestions only).</summary>
    public ReadmeFindings? Readme { get; set; }
    /// <summary>Where the pack came from (a site or store, e.g. "OpenGameArt"), so it can be found again.</summary>
    public string? Origin { get; set; }

    public bool HasUnityPackage => Entries.Any(e => e.Kind == AssetKind.UnityPackage);
    public bool HasSource => Entries.Any(e => e.Role == EntryRole.Source);
    public SourceChoice Source { get; set; } = SourceChoice.NotAsked;
    public bool KeepArchive { get; set; }
    /// <summary>
    /// The file the pack really came from when <see cref="SourcePath"/> is a zip the app made (a .blend's export).
    /// "Keep the original" and _ToDelete apply to this file. The made zip is the app's own temp file.
    /// </summary>
    public string? OriginalPath { get; set; }
    /// <summary>The original is a file you edit (a .blend): kept, it goes in the pack's _Source folder as a source file
    /// (listed on the Source page) instead of _Archives.</summary>
    public bool OriginalIsSource => OriginalPath != null && Classifier.Classify(OriginalPath) == AssetKind.SourceArt;
    public List<PlannedGroup> Groups { get; } = new();
    /// <summary>Models marked as other versions of a model during the review: main path → other paths (inside the archive).</summary>
    public Dictionary<string, List<string>> Shapes { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool LicenceResolved =>
        (LicenceEntry != null && Entries.Any(e => e.Path == LicenceEntry && e.Include))
        || (LicenceFromFile != null && File.Exists(LicenceFromFile))
        || (CopiedLicence != null && LicenceConfirmed)
        || (LicenceConfirmed && Licence != "Unknown" && Licence.Trim().Length > 0);

    /// <summary>What still blocks the import, or null when it's ready.</summary>
    public string? Blocker =>
        string.IsNullOrWhiteSpace(Name) ? "Give the pack a name."
        : !LicenceResolved ? "Every pack needs a licence: tick the licence file, pick one from your PC, or choose and confirm one."
        : HasSource && HasUnityPackage && Source == SourceChoice.NotAsked ? "Choose what to do with the source files."
        : !Entries.Any(e => e.Include && e.Role is EntryRole.Asset or EntryRole.Source) ? "Nothing is ticked to import."
        : null;

    public Dictionary<AssetKind, int> CountsByKind() =>
        Entries.Where(e => e.Include && e.Role == EntryRole.Asset).GroupBy(e => e.Kind).ToDictionary(g => g.Key, g => g.Count());

    /// <summary>Picked single files instead of an archive (see <see cref="LooseFiles"/>).</summary>
    public bool IsLoose => LooseFiles.IsLoose(SourcePath);
    /// <summary>Set when the files are added to a pack imported before: they go in its folder and its record.</summary>
    public string? ExistingPackId { get; set; }
    /// <summary>
    /// "Overwrite" on the already-imported pop-up: the earlier import whose files move to _ToDelete (undoable) just
    /// before this pack is imported. Nothing is ever overwritten.
    /// </summary>
    public string? ReplacePackId { get; set; }
    /// <summary>Why this pack looks like one imported before (shown on the review), or null.</summary>
    public string? DuplicateNote { get; set; }
    /// <summary>The existing pack's folder (library path), when adding to it.</summary>
    public string? ExistingFolder { get; set; }

    /// <summary>Where the pack goes in the library: Domain/Vendor/Pack.</summary>
    public string Destination => ExistingFolder ?? $"{OrganisePlanner.Safe(Domain)}/{OrganisePlanner.Safe(Vendor)}/{OrganisePlanner.Safe(Name)}";
}

public sealed class ImportResult
{
    public ImportedPack Record { get; init; } = new();
    public int Written { get; init; }
    public string? ArchiveMovedTo { get; init; }
    public List<string> Problems { get; } = new();
    /// <summary>Files of the earlier pack moved to _ToDelete by "Overwrite" (0 when nothing was replaced).</summary>
    public int Replaced { get; set; }
}

/// <summary>
/// The import review: read an archive (zip, rar, 7z), suggest name, vendor, place, tags and licence,
/// then extract only what was ticked. Mac junk never lands in the library. Never overwrites, never deletes:
/// the original archive is moved to _Archives (kept) or _ToDelete (not kept) only if it was already in the library.
/// </summary>
public static partial class PackImporter
{
    public static bool CanImport(string path) =>
        System.IO.Path.GetExtension(path).ToLowerInvariant() is ".zip" or ".rar" or ".7z";

    public static PackReview Analyse(string archivePath) => Analyse(archivePath, null);

    /// <param name="aliases">Author names seen before mapped to the name the user chose for them (e.g. "yughues" → "Nobiax").</param>
    public static PackReview Analyse(string archivePath, IReadOnlyDictionary<string, string>? aliases)
    {
        var listed = ArchiveReader.List(archivePath);
        var paths = listed.Select(e => e.Path.TrimStart('/')).ToList();
        var strip = ArchiveReader.CommonTopFolder(paths);
        bool loose = LooseFiles.IsLoose(archivePath);
        var review = new PackReview { SourcePath = archivePath, SourceBytes = loose ? listed.Sum(e => e.Size) : new FileInfo(archivePath).Length };
        bool hasPackage = paths.Any(p => p.EndsWith(".unitypackage", StringComparison.OrdinalIgnoreCase));
        // A download that is all source files ("POLYGON_Generic_SourceFiles.zip", or one whose only folder is "SourceFiles"):
        // everything in it is source, not just one folder.
        bool allSource = !loose && (SourceFiles.IsSourceFilesName(System.IO.Path.GetFileNameWithoutExtension(archivePath))
                                    || (strip.Length > 0 && SourceFiles.IsSourceFolderName(strip.TrimEnd('/').Split('/')[^1])));

        for (int i = 0; i < listed.Count; i++)
        {
            var p = paths[i];
            var inner = p.StartsWith(strip, StringComparison.Ordinal) ? p[strip.Length..] : p;
            var name = System.IO.Path.GetFileName(p);
            var kind = Classifier.Classify(p);
            var role = IsJunk(p) ? EntryRole.Junk
                : LicenceStore.IsLicenceName(name) ? EntryRole.Licence
                : IsLink(name, listed[i].Size) ? EntryRole.Link
                : kind != AssetKind.UnityPackage && (allSource || IsSource(inner, kind)) ? EntryRole.Source
                : EntryRole.Asset;
            review.Entries.Add(new ReviewEntry
            {
                Path = listed[i].Path, Inner = inner, Size = listed[i].Size, Kind = kind, Role = role,
                Include = role is EntryRole.Asset or EntryRole.Licence or EntryRole.Source,
            });
        }

        // Read the licence text (small files only) so the vendor and licence can be worked out from it.
        var licence = review.Entries.Where(e => e.Role == EntryRole.Licence && e.Size < 200_000)
            .OrderBy(e => e.Inner.Count(c => c == '/')).FirstOrDefault();
        if (licence != null)
        {
            review.LicenceEntry = licence.Path;
            try { review.LicenceText = Encoding.UTF8.GetString(ReadEntry(archivePath, licence.Path)); } catch (Exception) { }
        }

        review.Name = loose ? LooseFiles.NameOf(archivePath) : PackDetector.NiceName(System.IO.Path.GetFileName(archivePath));
        var (vendor, lic) = PackDetector.GuessVendor(review.Name, review.Entries.Select(e => e.Inner), review.LicenceText);
        review.Vendor = vendor;
        review.Licence = lic;
        // Names like "Synty - POLYGON Xmas" (made by Import downloads): drop the vendor prefix from the pack name.
        if (vendor != "Unknown" && review.Name.StartsWith(vendor + " - ", StringComparison.OrdinalIgnoreCase)) review.Name = review.Name[(vendor.Length + 3)..];

        ReadReadmes(review, aliases);

        var fake = review.Entries.Where(e => e.Role == EntryRole.Asset)
            .Select(e => new AssetRecord { Path = e.Inner, Name = e.Name, Kind = e.Kind, Size = e.Size, Extension = System.IO.Path.GetExtension(e.Name) }).ToList();
        review.Domain = hasPackage && fake.All(f => f.Kind is not AssetKind.Audio) ? "3D" : PackDetector.GuessDomain(review.Name, fake);
        review.Tags = SuggestPackTags(review, fake);
        // Without a Unity package there's nothing to weigh them against: keep them (in the pack's _Source folder) unless you say otherwise.
        if (review.HasSource && !hasPackage) review.Source = SourceChoice.KeepInSourceFolder;
        return review;
    }

    /// <summary>
    /// Reads the pack's small text files (readme, credits, licence) for a licence, author names and source sites.
    /// Only fills what's still unknown, and never confirms a licence: the user ticks that.
    /// </summary>
    public static void ReadReadmes(PackReview review, IReadOnlyDictionary<string, string>? aliases = null)
    {
        var texts = new List<(string Path, string Text)>();
        foreach (var e in review.Entries.Where(e => e.Role != EntryRole.Junk && ReadmeScanner.IsCandidate(e.Path, e.Size))
                     .OrderBy(e => ReadmeScanner.Priority(e.Path)).ThenBy(e => e.Inner.Count(c => c == '/')).Take(10))
        {
            try { texts.Add((e.Path, Encoding.UTF8.GetString(ReadEntry(review.SourcePath, e.Path)))); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or NotSupportedException) { }
        }
        if (texts.Count == 0) return;
        var f = ReadmeScanner.Scan(texts);
        if (aliases != null) ReadmeScanner.ApplyAliases(f, aliases);
        review.Readme = f;
        if (review.Vendor == "Unknown" && f.Authors.Count > 0) review.Vendor = f.Authors[0].Name;
        if (review.Licence is "Unknown" or "" && f.Licence != null) review.Licence = f.Licence;
        review.Origin ??= f.Sites.FirstOrDefault();
    }

    /// <summary>Pack-wide tag suggestions: tags that the pack's name or at least a fifth of its files suggest.</summary>
    public static List<string> SuggestPackTags(PackReview review, List<AssetRecord> files)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files.Take(2000))
            foreach (var t in TagSuggester.Suggest(f, review.Name)) counts[t] = counts.GetValueOrDefault(t) + 1;
        int need = Math.Max(1, files.Count / 5);
        var fromName = TagSuggester.Suggest(new AssetRecord { Path = review.Name, Name = review.Name, Kind = AssetKind.Other }, review.Name);
        var tags = counts.Where(kv => kv.Value >= need).Select(kv => kv.Key).Concat(fromName);
        return Model.Tags.WithCredits(Model.Tags.Parse(string.Join(",", tags)), review.Vendor, review.Origin);
    }

    /// <summary>Mac zip leftovers and OS junk: never extracted.</summary>
    public static bool IsJunk(string path)
    {
        var name = System.IO.Path.GetFileName(path);
        return path.StartsWith("__MACOSX/", StringComparison.Ordinal) || path.Contains("/__MACOSX/", StringComparison.Ordinal)
            || name.StartsWith("._", StringComparison.Ordinal) || name == ".DS_Store"
            || name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase) || name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Shortcut files and small "donate / follow me" notes that come with free packs.</summary>
    public static bool IsLink(string name, long size)
    {
        var ext = System.IO.Path.GetExtension(name).ToLowerInvariant();
        if (ext is ".url" or ".webloc" or ".lnk") return true;
        if (ext is not (".txt" or ".html" or ".htm") || size > 8_000) return false;
        return LinkName().IsMatch(System.IO.Path.GetFileNameWithoutExtension(name));
    }

    [GeneratedRegex(@"donat|patreon|ko-?fi|paypal|support[ _-]?me|follow|website|links?\b|more[ _-]?assets|itch|discord|twitter|youtube|buy[ _-]?me", RegexOptions.IgnoreCase)]
    private static partial Regex LinkName();

    /// <summary>Synty-style source files: a SourceFiles / Source folder, or a zip with "Source" in its name
    /// ("Adult_Face_Plates_SourceFiles.zip"). Unity packages never are.</summary>
    public static bool IsSource(string inner, AssetKind kind)
    {
        if (kind == AssetKind.UnityPackage) return false;
        var segs = inner.Split('/');
        if (segs.Take(segs.Length - 1).Any(SourceFiles.IsSourceFolderName)) return true;
        return kind == AssetKind.Archive && SourceFiles.HasSourceWord(System.IO.Path.GetFileNameWithoutExtension(inner));
    }

    public static byte[] ReadEntry(string archivePath, string entryPath)
    {
        if (LooseFiles.IsLoose(archivePath)) return File.ReadAllBytes(LooseFiles.Map(archivePath)[entryPath]);
        using var archive = ArchiveFactory.OpenArchive(archivePath);
        var e = archive.Entries.FirstOrDefault(x => !x.IsDirectory && x.Key?.Replace('\\', '/') == entryPath)
                ?? throw new FileNotFoundException("Not in the archive", entryPath);
        using var s = e.OpenEntryStream();
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>Copies one entry out to a temp file for previewing. Returns its path.</summary>
    public static string ExtractForPreview(string archivePath, string entryPath, string tempDir)
    {
        // One folder per archive and entry folder: two packs (or two folders) can both have "Chest.obj" or "Texture.png".
        var key = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(
            System.IO.Path.GetFullPath(archivePath) + "|" + (System.IO.Path.GetDirectoryName(entryPath.Replace('\\', '/')) ?? ""))))[..16];
        tempDir = System.IO.Path.Combine(tempDir, key);
        Directory.CreateDirectory(tempDir);
        var dest = System.IO.Path.Combine(tempDir, OrganisePlanner.Safe(System.IO.Path.GetFileName(entryPath)));
        if (!File.Exists(dest)) File.WriteAllBytes(dest, ReadEntry(archivePath, entryPath));
        return dest;
    }

    /// <summary>Space the import needs: ticked files, plus the archive itself if it's kept and comes from outside the library.</summary>
    public static long BytesNeeded(PackReview r, LibraryPaths paths) =>
        r.Entries.Where(e => e.Include && (e.Role != EntryRole.Source || r.Source != SourceChoice.Discard)).Sum(e => e.Size)
        + (r.KeepArchive && !r.IsLoose && !PathSafety.IsInside(r.OriginalPath ?? r.SourcePath, paths.Root) ? r.SourceBytes : 0);

    /// <summary>Where each ticked entry goes (library paths). Unity packages go with the others in "Unity Packages/Vendor".</summary>
    public static List<(ReviewEntry Entry, string To)> Targets(PackReview r, LibraryPaths paths) => Targets(r, paths, PackFolder(r, paths));

    /// <summary>The pack's folder in the library: the one it was added to, or a new one (never a folder that already has files).</summary>
    public static string PackFolder(PackReview r, LibraryPaths paths) => r.ExistingFolder ?? UniqueFolder(paths, r.Destination);

    private static List<(ReviewEntry Entry, string To)> Targets(PackReview r, LibraryPaths paths, string dest)
    {
        var list = new List<(ReviewEntry, string)>();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in r.Entries.Where(e => e.Include))
        {
            if (e.Role is EntryRole.Junk or EntryRole.Licence) continue; // licences go to _Licenses, see Apply
            if (e.Role == EntryRole.Source && r.Source == SourceChoice.Discard) continue;
            var inner = string.Join('/', e.Inner.Split('/').Select(OrganisePlanner.Safe));
            string to = e.Kind == AssetKind.UnityPackage
                ? $"{PackDetector.UnityPackagesFolder}/{OrganisePlanner.Safe(r.Vendor)}/{OrganisePlanner.Safe(e.Name)}"
                : e.Role == EntryRole.Source ? $"{dest}/_Source/{inner}" : $"{dest}/{inner}";
            var stem = to; int n = 2;
            while (taken.Contains(to) || File.Exists(paths.Full(to)))
                to = $"{System.IO.Path.ChangeExtension(stem, null)} ({n++}){System.IO.Path.GetExtension(stem)}";
            taken.Add(to);
            list.Add((e, to));
        }
        return list;
    }

    private static string UniqueFolder(LibraryPaths paths, string rel)
    {
        var r = rel;
        for (int i = 2; Directory.Exists(paths.Full(r)) && Directory.EnumerateFileSystemEntries(paths.Full(r)).Any(); i++) r = $"{rel} ({i})";
        return r;
    }

    /// <summary>
    /// Extracts the ticked files, stores the licence in _Licenses and links it, records the import, and moves the
    /// archive (only if it's inside the library) to _Archives or _ToDelete. Returns what happened.
    /// </summary>
    public static ImportResult Apply(PackReview r, Catalogue cat, LibraryPaths paths, DateTime now, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (r.Blocker is { } why) throw new InvalidOperationException(why);
        // "Overwrite": the earlier import moves to _ToDelete first (its own undoable batch), so the new one takes its place.
        var replaceNotes = new List<string>(); int replaced = 0;
        if (r.ReplacePackId != null && cat.Imported.FirstOrDefault(p => p.Id == r.ReplacePackId) is { } earlier)
        {
            // The files being imported stay put until they've been read: an archive, a .blend, or picked single files.
            var inputs = new List<string?> { r.SourcePath, r.OriginalPath };
            if (r.IsLoose) inputs.AddRange(LooseFiles.Map(r.SourcePath).Values);
            var plan = AlreadyImported.PlanReplace(earlier, cat, paths, inputs.ToArray());
            if (plan.Files.Count > 0)
            {
                var (moved, fails, _) = LibraryDelete.Move(plan, cat, paths, now);
                replaced = moved;
                foreach (var f in fails) replaceNotes.Add($"Couldn't move the old {f.From} to _ToDelete: {f.Reason}");
            }
        }
        var dest = PackFolder(r, paths);
        var targets = Targets(r, paths, dest);
        var ops = new FileOps(paths);
        var batch = ops.NewBatch();
        ops.Log(new JournalEntry { Batch = batch, Label = "Import", Time = now, Op = "extract", From = r.SourcePath, To = r.Destination });

        // 1. Licence into _Licenses (copied or written, never moved from your PC).
        byte[] licenceBytes; string licenceName;
        if (r.LicenceEntry != null && r.Entries.Any(e => e.Path == r.LicenceEntry && e.Include))
        {
            licenceBytes = ReadEntry(r.SourcePath, r.LicenceEntry);
            licenceName = $"{r.Vendor} - {r.Name} - {System.IO.Path.GetFileName(r.LicenceEntry)}";
        }
        else if (r.LicenceFromFile != null)
        {
            licenceBytes = File.ReadAllBytes(r.LicenceFromFile);
            licenceName = System.IO.Path.GetFileName(r.LicenceFromFile);
        }
        else if (r.CopiedLicence != null)
        {
            // Copied from another pack in the same import and confirmed for this one. Same text = stored once.
            licenceBytes = r.CopiedLicence;
            licenceName = $"{r.Vendor} - {r.Name} - {r.CopiedLicenceName ?? "licence.txt"}";
        }
        else if (SavedLicences.ByName(SavedLicences.Load(paths), r.Licence) is { } saved && SavedLicences.LatestCopy(paths, saved) is { } copy)
        {
            // A licence saved from a web page (Tools): the pack points at its newest dated copy, already in _Licenses.
            licenceBytes = copy.Bytes;
            licenceName = copy.Name;
        }
        else
        {
            licenceBytes = Encoding.UTF8.GetBytes(LicenceStore.BuildText(r.Licence, r.Vendor == "Unknown" ? null : r.Vendor, r.LicenceNotes, r.Name, now));
            licenceName = $"{r.Licence} licence.txt";
        }
        var licenceFile = LicenceStore.Store(paths, licenceBytes, licenceName);
        // Other licence files in the pack (e.g. a second language) are stored too, linked the same way.
        foreach (var extra in r.Entries.Where(e => e.Include && e.Role == EntryRole.Licence && e.Path != r.LicenceEntry))
        {
            try { LicenceStore.Store(paths, ReadEntry(r.SourcePath, extra.Path), $"{r.Vendor} - {r.Name} - {extra.Name}"); }
            catch (Exception ex) when (ex is IOException or InvalidDataException) { }
        }

        // The readme the licence was read from is kept beside it as proof (stored once, like any licence file).
        if (r.LicenceConfirmed && r.Readme?.LicenceFile is { } said && said != r.LicenceEntry && r.Licence == r.Readme.Licence)
        {
            try { LicenceStore.Store(paths, ReadEntry(r.SourcePath, said), $"{r.Vendor} - {r.Name} - {System.IO.Path.GetFileName(said)}"); }
            catch (Exception ex) when (ex is IOException or InvalidDataException) { }
        }

        // 2. Extract the ticked files. Never overwrite.
        var result = new ImportResult();
        var written = new List<string>();
        var byPath = targets.ToDictionary(t => t.Entry.Path, t => t.To);
        if (r.IsLoose)
        {
            // Single files: copied in (the originals stay as they are, see step 3).
            var map = LooseFiles.Map(r.SourcePath);
            foreach (var (entry, to) in byPath)
            {
                ct.ThrowIfCancellationRequested();
                var full = paths.Full(to);
                if (!PathSafety.IsInside(full, paths.Root)) { result.Problems.Add($"Skipped {entry}: it points outside the library."); continue; }
                if (File.Exists(full)) { result.Problems.Add($"Skipped {to}: a file is already there."); continue; }
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
                File.Copy(map[entry], full, overwrite: false);
                written.Add(to);
                progress?.Report(to);
            }
        }
        else
        using (var archive = ArchiveFactory.OpenArchive(r.SourcePath))
        {
            foreach (var e in archive.Entries.Where(x => !x.IsDirectory && x.Key != null))
            {
                ct.ThrowIfCancellationRequested();
                if (!byPath.TryGetValue(e.Key!.Replace('\\', '/'), out var to)) continue;
                var full = paths.Full(to);
                if (!PathSafety.IsInside(full, paths.Root)) { result.Problems.Add($"Skipped {e.Key}: it points outside the library."); continue; }
                if (File.Exists(full)) { result.Problems.Add($"Skipped {to}: a file is already there."); continue; }
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
                using (var src = e.OpenEntryStream())
                using (var dst = new FileStream(full, FileMode.CreateNew, FileAccess.Write))
                    src.CopyTo(dst);
                if (e.LastModifiedTime is { } t) File.SetLastWriteTime(full, t);
                written.Add(to);
                progress?.Report(to);
            }
        }

        // 3. The archive: kept in _Archives, or moved to _ToDelete. Archives outside the library are left where they are.
        string? kept = null, movedTo = null;
        var original = r.OriginalPath ?? r.SourcePath;
        if (r.IsLoose)
        {
            // Picked files already inside the library now have a copy in the pack: unless you keep them, the
            // originals go to _ToDelete (Put back restores them). Files outside the library are left alone.
            if (!r.KeepArchive)
                foreach (var f in LooseFiles.Map(r.SourcePath).Values.Where(f => PathSafety.IsInside(f, paths.Root)))
                {
                    var rel = System.IO.Path.GetRelativePath(paths.Root, f).Replace('\\', '/');
                    if (written.Contains(rel, StringComparer.OrdinalIgnoreCase)) continue;
                    var to = $"{PackDetector.ToDeleteFolder}/Imported files/{System.IO.Path.GetFileName(rel)}";
                    for (int i = 2; File.Exists(paths.Full(to)); i++) to = $"{PackDetector.ToDeleteFolder}/Imported files/{System.IO.Path.GetFileNameWithoutExtension(rel)} ({i}){System.IO.Path.GetExtension(rel)}";
                    var err = ops.Move(rel, to, batch, "Import", cat);
                    if (err != null) result.Problems.Add($"Imported, but couldn't move {rel}: {err}");
                }
        }
        else if (PathSafety.IsInside(original, paths.Root))
        {
            var rel = System.IO.Path.GetRelativePath(paths.Root, original).Replace('\\', '/');
            // A kept .blend is a source file of the pack: it goes in the pack's _Source folder (moved, so Undo puts it back).
            var folder = !r.KeepArchive ? $"{PackDetector.ToDeleteFolder}/Imported archives"
                : r.OriginalIsSource ? $"{dest}/_Source" : PackDetector.ArchivesFolder;
            var to = $"{folder}/{System.IO.Path.GetFileName(rel)}";
            for (int i = 2; File.Exists(paths.Full(to)); i++) to = $"{folder}/{System.IO.Path.GetFileNameWithoutExtension(rel)} ({i}){System.IO.Path.GetExtension(rel)}";
            var err = ops.Move(rel, to, batch, "Import", cat);
            if (err != null) result.Problems.Add($"Imported, but couldn't move the archive: {err}");
            else { movedTo = to; if (r.KeepArchive) kept = to; }
        }
        else if (r.KeepArchive)
        {
            var folder = r.OriginalIsSource ? $"{dest}/_Source" : PackDetector.ArchivesFolder;
            var to = $"{folder}/{System.IO.Path.GetFileName(original)}";
            for (int i = 2; File.Exists(paths.Full(to)); i++) to = $"{folder}/{System.IO.Path.GetFileNameWithoutExtension(original)} ({i}){System.IO.Path.GetExtension(original)}";
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(paths.Full(to))!);
            File.Copy(original, paths.Full(to), overwrite: false); // a copy: the original outside the library isn't touched
            kept = to; movedTo = to;
        }

        // A .blend kept as a source file is one of the pack's files: same pack, same licence.
        if (kept != null && r.OriginalIsSource) written.Add(kept);

        // 4. Remember the import and the licence link.
        var record = new ImportedPack
        {
            Name = r.Name, Vendor = r.Vendor, Origin = string.IsNullOrWhiteSpace(r.Origin) ? null : r.Origin.Trim(), Licence = r.Licence, LicenceFile = licenceFile, SourceName = System.IO.Path.GetFileName(original),
            SourceBytes = r.SourceBytes, ImportedUtc = now.ToUniversalTime(), KeptArchive = kept, Files = written, Tags = r.Tags.ToList(),
            Cover = written.FirstOrDefault(w => Regex.IsMatch(System.IO.Path.GetFileName(w), @"icon|cover|preview|thumb", RegexOptions.IgnoreCase)
                                                && Classifier.IsPreviewableImage(System.IO.Path.GetExtension(w))),
        };
        if (record.Licence == "Unknown") record.Licence = "See licence file";
        // Added to a pack imported before: its record gets the new files and tags.
        if (r.ExistingPackId != null && cat.Imported.FirstOrDefault(p => p.Id == r.ExistingPackId) is { } existing)
        {
            foreach (var w in written) if (!existing.Files.Contains(w, StringComparer.OrdinalIgnoreCase)) existing.Files.Add(w);
            foreach (var t in r.Tags) if (!existing.Tags.Contains(t, StringComparer.OrdinalIgnoreCase)) existing.Tags.Add(t);
            existing.SourceBytes += r.SourceBytes;
            existing.Cover ??= record.Cover;
            record = existing;
        }
        else cat.Imported.Add(record);
        // Groups decided before the import (the .blend grouping screen), now pointing at the real library files.
        // Planned groups name files by their path in the archive. Analyse strips a shared top folder from Inner
        // (a .blend with no textures gives only "Models/..."), so match on the full archive path.
        var at = targets.Where(t => written.Contains(t.To)).ToDictionary(t => t.Entry.Path.Replace('\\', '/').TrimStart('/'), t => t.To, StringComparer.OrdinalIgnoreCase);
        foreach (var pg in r.Groups)
        {
            if (!at.TryGetValue(pg.Main, out var main)) continue;
            var g = new AssetGroup
            {
                Name = pg.Name, MainId = AssetRecord.MakeId(main, null), PackId = record.Id, Confirmed = true,
                RelatedIds = pg.Related.Where(at.ContainsKey).Select(x => AssetRecord.MakeId(at[x], null)).ToList(),
            };
            var variants = pg.Variants.Select(v => new TextureVariant { Name = v.Name, TextureIds = v.Files.Where(at.ContainsKey).Select(x => AssetRecord.MakeId(at[x], null)).ToList() })
                .Where(v => v.TextureIds.Count > 0).ToList();
            if (variants.Count > 0) g.Variants = variants;
            if (pg.Colours is { Count: > 0 }) g.Colours = pg.Colours;
            if (pg.MapKinds is { Count: > 0 })
                g.MapKinds = pg.MapKinds.Where(kv => at.ContainsKey(kv.Key)).ToDictionary(kv => AssetRecord.MakeId(at[kv.Key], null), kv => kv.Value, StringComparer.OrdinalIgnoreCase);
            cat.Groups.Add(g);
        }
        // Variations marked in the review: one library entry with a Shape picker.
        foreach (var (mainPath, otherPaths) in r.Shapes)
        {
            if (!at.TryGetValue(mainPath, out var mainTo)) continue;
            var main = new AssetRecord { Id = AssetRecord.MakeId(mainTo, null), Name = System.IO.Path.GetFileName(mainTo) };
            var others = otherPaths.Where(at.ContainsKey).Select(p => new AssetRecord { Id = AssetRecord.MakeId(at[p], null), Name = System.IO.Path.GetFileName(at[p]) }).ToList();
            if (others.Count == 0) continue;
            var g = GroupEdit.JoinShapes(cat, null, main, others);
            g.PackId ??= record.Id;
        }
        LicenceStore.Link(cat, licenceFile, record.Licence, r.Vendor == "Unknown" ? null : r.Vendor, written);
        var done = new ImportResult { Record = record, Written = written.Count, ArchiveMovedTo = movedTo, Replaced = replaced };
        done.Problems.AddRange(replaceNotes);
        done.Problems.AddRange(result.Problems);
        return done;
    }
}
