using System.Text.RegularExpressions;
using AssetLibrarian.Core.Model;

namespace AssetLibrarian.Core.Scanning;

/// <summary>Works out which pack a file belongs to, and guesses vendor, licence and domain for packs.</summary>
public static partial class PackDetector
{
    /// <summary>Top-level folders the app manages itself.</summary>
    public const string InboxFolder = "_Inbox";
    public const string ArchivesFolder = "_Archives";
    public const string ToDeleteFolder = "_ToDelete";
    public const string AppFolder = ".assetlibrarian";
    /// <summary>Where Tidy up gathers every .unitypackage, one sub-folder per vendor.</summary>
    public const string UnityPackagesFolder = "Unity Packages";
    /// <summary>Original .blend files after "Split all .blends". Not scanned, so they stay out of the library view.</summary>
    public const string BlendSourcesFolder = "_Blend Sources";
    /// <summary>Every licence file in the library lives here once; packs link to theirs.</summary>
    public const string LicensesFolder = "_Licenses";

    public static readonly string[] Domains = { "3D", "Audio", "VFX", "2D", "Mixed", "Tools" };

    /// <summary>
    /// Folders that just group packs (e.g. "FX", "~ TO SORT ~"). The pack is the folder one level below them,
    /// and a loose file directly inside one is its own pack. Extra names can be added in settings.
    /// </summary>
    public static readonly HashSet<string> GroupingFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "FX", "SFX", "Audio", "Sound", "Sounds", "Music", "3D", "2D", "VFX", "Models", "Textures", "Animations",
        "Packs", "Assets", "Downloads", "Unsorted", "To Sort", "ToSort", "Inbox", "Mixed", "Tools",
        InboxFolder, ToDeleteFolder, ArchivesFolder, UnityPackagesFolder,
    };

    /// <summary>True for a library path inside _ToDelete: files waiting to be deleted, which browsing leaves out.</summary>
    public static bool InQuarantine(string relPath) =>
        relPath.StartsWith(ToDeleteFolder + "/", StringComparison.OrdinalIgnoreCase) || relPath.Equals(ToDeleteFolder, StringComparison.OrdinalIgnoreCase);

    public static bool IsGroupingFolder(string name)
    {
        var trimmed = name.Trim(' ', '~', '_', '-', '.');
        return GroupingFolders.Contains(name) || GroupingFolders.Contains(trimmed)
               || trimmed.Contains("sort", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Pack key for a loose file (relative path, '/' separated).
    /// Organised layout: Domain/Vendor/Pack/... gives "Domain/Vendor/Pack".
    /// Grouping folder: FX/Pack/... gives "FX/Pack"; a file directly in a grouping folder is its own pack.
    /// Otherwise the top folder is the pack. .zip and .unitypackage files are always their own pack,
    /// because each is a separate download.
    /// </summary>
    public static string PackKeyFor(string relPath)
    {
        var kind = Classifier.Classify(relPath);
        var segs = relPath.Split('/');
        // Inside an organised pack folder (Domain/Vendor/Pack/...), everything belongs to that pack: the source zip in
        // its _Source folder included. Anywhere else, a .zip or .unitypackage is its own pack (a separate download).
        if (segs.Length >= 4 && Domains.Contains(segs[0], StringComparer.OrdinalIgnoreCase))
            return $"{segs[0]}/{segs[1]}/{segs[2]}";
        if (kind is AssetKind.UnityPackage or AssetKind.Archive) return relPath;
        if (segs.Length == 1) return relPath;

        if (IsGroupingFolder(segs[0]))
            return segs.Length >= 3 ? $"{segs[0]}/{segs[1]}" : relPath;

        return segs[0];
    }

    /// <summary>A readable pack name: drops extensions, Unity version tags, "SourceFiles" and version numbers.
    /// "POLYGON_Holiday_2025_Unity_2022_3_v1_1_1_URP.unitypackage" gives "POLYGON Holiday 2025".</summary>
    public static string NiceName(string key)
    {
        var last = key.Split('/').Last();
        var ext = System.IO.Path.GetExtension(last);
        if (ext.Equals(".zip", StringComparison.OrdinalIgnoreCase) || ext.Equals(".unitypackage", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".rar", StringComparison.OrdinalIgnoreCase) || ext.Equals(".7z", StringComparison.OrdinalIgnoreCase))
            last = System.IO.Path.GetFileNameWithoutExtension(last);
        last = DriveStamp().Replace(last, "");
        string prev;
        do
        {
            prev = last;
            last = NoiseSuffix().Replace(last, "");
        } while (last != prev && last.Length > 0);
        last = last.Replace('_', ' ');
        last = MultiSpace().Replace(last, " ").Trim(' ', '-', '.');
        return last.Length == 0 ? key.Split('/').Last() : last;
    }

    /// <summary>
    /// Puts a .unitypackage (in "Unity Packages/Vendor") or a kept archive or .blend (in "_Archives") into the organised pack folder
    /// it came with, so one pack shows as one card instead of three. The import record says which files arrived together;
    /// for packs imported before that, or moved since, the names have to match (same vendor, same name apart from
    /// "Pack", version and Unity tags) and only one folder may fit. Call after <see cref="PackKeyFor"/> has set the keys.
    /// </summary>
    public static void JoinPacks(IReadOnlyList<AssetRecord> assets, IEnumerable<ImportedPack>? imported)
    {
        static bool IsFolderKey(string key)
        {
            var s = key.Split('/');
            return s.Length == 3 && Domains.Contains(s[0], StringComparer.OrdinalIgnoreCase);
        }
        var folderKeys = assets.Select(a => a.PackKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        folderKeys.RemoveWhere(k => !IsFolderKey(k));
        if (folderKeys.Count == 0) return;

        // 1. What the import review recorded: every file of one import belongs with that import's pack folder.
        var byImport = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ip in imported ?? Enumerable.Empty<ImportedPack>())
        {
            var folder = ip.Files.Select(PackKeyFor).Where(folderKeys.Contains).GroupBy(k => k, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
            if (folder == null) continue;
            foreach (var f in ip.Files) byImport.TryAdd(f, folder);
            if (ip.KeptArchive != null) byImport.TryAdd(ip.KeptArchive, folder);
        }

        // 2. Name match, as a fallback.
        var byName = folderKeys.GroupBy(k => (Vendor: k.Split('/')[1].ToLowerInvariant(), Name: JoinKey(NiceName(k))))
            .ToDictionary(g => g.Key, g => g.ToList());
        var byNameAnyVendor = folderKeys.GroupBy(k => JoinKey(NiceName(k))).ToDictionary(g => g.Key, g => g.ToList());

        // Every entry inside a package has the package's path and key, so each path is worked out once.
        var done = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var a in assets)
        {
            if (!a.PackKey.Equals(a.Path, StringComparison.OrdinalIgnoreCase)) continue; // already in a folder pack
            if (done.TryGetValue(a.Path, out var known)) { a.PackKey = known; continue; }
            Join(a);
            done[a.Path] = a.PackKey;
        }

        void Join(AssetRecord a)
        {
            var kind = Classifier.Classify(a.Path);
            // A .blend kept by the import (older versions put it in _Archives) belongs to the pack made from it too.
            if (kind is not (AssetKind.UnityPackage or AssetKind.Archive or AssetKind.SourceArt)) return;
            if (byImport.TryGetValue(a.Path, out var target)) { a.PackKey = target; return; }
            var segs = a.Path.Split('/');
            if (kind == AssetKind.SourceArt && !(segs.Length >= 2 && segs[0].Equals(ArchivesFolder, StringComparison.OrdinalIgnoreCase))) return;
            var name = JoinKey(NiceName(kind == AssetKind.SourceArt ? System.IO.Path.ChangeExtension(a.Path, null) : a.Path));
            if (name.Length == 0) return;
            List<string>? fits = null;
            if (segs.Length == 3 && segs[0].Equals(UnityPackagesFolder, StringComparison.OrdinalIgnoreCase))
                byName.TryGetValue((segs[1].ToLowerInvariant(), name), out fits);
            else if (segs.Length >= 2 && segs[0].Equals(ArchivesFolder, StringComparison.OrdinalIgnoreCase))
            {
                // _Archives has no vendor folder: if the name says who made it ("Kenney - Starter.zip"), the folder must agree.
                var said = GuessVendor(a.Path, Array.Empty<string>(), null).Vendor;
                if (byNameAnyVendor.TryGetValue(name, out var any))
                    fits = said == "Unknown" ? any : any.Where(k => k.Split('/')[1].Equals(said, StringComparison.OrdinalIgnoreCase)).ToList();
            }
            if (fits is { Count: 1 }) a.PackKey = fits[0];
        }
    }

    /// <summary>Name key for joining packs: like <see cref="MatchKey"/>, plus "Pack" at the end and vendor-prefix
    /// spellings ("Synty - X") ignored, so "POLYGON - Santa Pack" and "POLYGON_Santa_Unity_2022_3" agree.</summary>
    internal static string JoinKey(string niceName)
    {
        var k = MatchKey(niceName);
        if (k.EndsWith("pack", StringComparison.Ordinal) && k.Length > 4) k = k[..^4];
        foreach (var (_, vendor, _) in VendorRules)
        {
            var v = MatchKey(vendor);
            if (k.StartsWith(v, StringComparison.Ordinal) && k.Length > v.Length + 3) { k = k[v.Length..]; break; }
        }
        return k;
    }

    /// <summary>Lower-case letters and digits only, used to pair "X_SourceFiles.zip" with "X_Unity.unitypackage".</summary>
    public static string MatchKey(string niceName) =>
        new string(niceName.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    private static readonly (Regex Pattern, string Vendor, string Licence)[] VendorRules =
    {
        (new Regex(@"(?i:synty)|(?:^|/)(?:POLYGON|SIMPLE|SIDEKICK)[ _]"), "Synty", "Synty licence - check which"),
        (new Regex(@"kenney", RegexOptions.IgnoreCase), "Kenney", "CC0"),
        (new Regex(@"quaternius", RegexOptions.IgnoreCase), "Quaternius", "CC0 - check pack"),
        (new Regex(@"gdc[ _]?\d{4}|game ?audio ?gdc", RegexOptions.IgnoreCase), "Sonniss", "Sonniss GDC bundle licence: commercial OK, no credit; no AI training; don't share the raw sounds"),
        (new Regex(@"sonniss", RegexOptions.IgnoreCase), "Sonniss", "Sonniss licence - check which (GDC bundle or purchased library)"),
        (new Regex(@"mixamo", RegexOptions.IgnoreCase), "Mixamo", "Adobe Mixamo terms"),
        (new Regex(@"meshy", RegexOptions.IgnoreCase), "Meshy", "Meshy paid output"),
        (new Regex(@"kay ?lousberg", RegexOptions.IgnoreCase), "Kay Lousberg", "CC0 - check pack"),
    };

    /// <summary>
    /// A licence file can state its pack's details outright with header lines near the top:
    /// "Asset Librarian licence: &lt;label&gt;" and "Asset Librarian vendor: &lt;name&gt;". These win over every guess.
    /// </summary>
    public static (string? Vendor, string? Licence) ReadHeader(string? licenceText)
    {
        if (string.IsNullOrEmpty(licenceText)) return (null, null);
        string? Line(string key)
        {
            var m = Regex.Match(licenceText, @"^\s*Asset Librarian " + key + @"\s*:\s*(.+?)\s*$", RegexOptions.IgnoreCase | RegexOptions.Multiline);
            return m.Success && m.Groups[1].Value.Length > 0 ? m.Groups[1].Value : null;
        }
        return (Line("vendor"), Line("licen[cs]e"));
    }

    /// <summary>Guess vendor and licence from the pack's name, paths and any licence/readme text found inside it.</summary>
    public static (string Vendor, string Licence) GuessVendor(string packKey, IEnumerable<string> samplePaths, string? licenceText)
    {
        var (hv, hl) = ReadHeader(licenceText);
        if (hl != null) return (hv ?? GuessVendor(packKey, samplePaths, null).Vendor, hl);

        foreach (var (pattern, vendor, licence) in VendorRules)
            if (pattern.IsMatch(packKey)) return (vendor, licence);

        foreach (var p in samplePaths.Take(200))
            foreach (var (pattern, vendor, licence) in VendorRules)
                if (pattern.IsMatch(p)) return (vendor, licence);

        if (!string.IsNullOrEmpty(licenceText))
        {
            foreach (var (pattern, vendor, licence) in VendorRules)
                if (pattern.IsMatch(licenceText)) return (vendor, licence);
            if (Regex.IsMatch(licenceText, @"\bCC0\b|creative ?commons ?zero|public domain", RegexOptions.IgnoreCase)) return ("Unknown", "CC0 (from licence file)");
            if (Regex.IsMatch(licenceText, @"CC[ -]BY[ -]4\.0|Attribution 4\.0", RegexOptions.IgnoreCase)) return ("Unknown", "CC BY 4.0 (credit needed)");
            if (Regex.IsMatch(licenceText, @"Unity Asset Store|Standard Unity Asset Store EULA", RegexOptions.IgnoreCase)) return ("Unity Asset Store", "Asset Store EULA");
        }
        return ("Unknown", "Unknown");
    }

    /// <summary>Main area of a pack from the byte share of each kind.</summary>
    public static string GuessDomain(string packKey, IReadOnlyCollection<AssetRecord> assets)
    {
        if (assets.Count == 0) return "Mixed";
        long total = Math.Max(1, assets.Sum(a => a.Size));
        long audio = assets.Where(a => a.Kind == AssetKind.Audio).Sum(a => a.Size);
        int models = assets.Count(a => a.Kind is AssetKind.Model or AssetKind.Prefab);
        int vfx = assets.Count(a => a.Kind == AssetKind.VfxData || a.Path.Contains("particle", StringComparison.OrdinalIgnoreCase));
        int textures = assets.Count(a => a.Kind == AssetKind.Texture);
        int scripts = assets.Count(a => a.Kind == AssetKind.Script);

        if (audio > total * 0.7) return "Audio";
        if (Regex.IsMatch(packKey, @"\bvfx\b|\bfx\b|particle|effects", RegexOptions.IgnoreCase) || vfx > assets.Count * 0.3) return "VFX";
        if (models > 0) return "3D";
        if (scripts > assets.Count * 0.5) return "Tools";
        if (textures > assets.Count * 0.6) return "2D";
        return "Mixed";
    }

    [GeneratedRegex(@"[ _\-]+(?:SourceFiles|Source_Files|Source|Unity|URP|HDRP|BiRP|Built-?in|v\d+(?:[._]\d+)*[a-z]?|20\d\d[._]\d+(?:[._]\d+)?|\d+(?:\.\d+){1,3})$", RegexOptions.IgnoreCase)]
    private static partial Regex NoiseSuffix();

    /// <summary>Google Drive adds "-20261204T063622Z-1-001" to folders it zips for download.</summary>
    [GeneratedRegex(@"-\d{8}T\d{6}Z-\d+-\d{3}")]
    private static partial Regex DriveStamp();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiSpace();
}
