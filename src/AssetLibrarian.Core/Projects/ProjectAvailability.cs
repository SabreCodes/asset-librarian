using System.Text;
using AssetLibrarian.Core.Export;
using AssetLibrarian.Core.Import;
using AssetLibrarian.Core.Model;

namespace AssetLibrarian.Core.Projects;

/// <summary>A pack a project could use, with what's needed to list it.</summary>
public sealed record AvailablePack(string Library, string LibraryName, Catalogue Catalogue, PackInfo Pack, string? Warning);

/// <summary>
/// What a project COULD use: every asset in the libraries, vendors and packs picked for it (<see cref="ProjectEntry.Available"/>),
/// with a Sent / Available status from the project's links. Only builds lists: nothing is copied into the project and
/// nothing is written to its folder.
/// </summary>
public static class ProjectAvailability
{
    public const string Folder = "available/";

    /// <summary>The packs the project's picks cover, each once, in library, vendor, name order.</summary>
    public static List<AvailablePack> Packs(ProjectEntry p, Func<string, Catalogue?> catalogueOf, Func<string, string> libraryName)
    {
        var list = new List<AvailablePack>();
        foreach (var root in p.Available.Select(s => s.Library).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var cat = catalogueOf(root);
            if (cat == null) continue;
            var picks = p.Available.Where(s => AppSettings.SamePath(s.Library, root)).ToList();
            foreach (var pack in cat.Packs.Where(k => picks.Any(s => s.Covers(root, k)))
                         .OrderBy(k => k.Vendor, StringComparer.OrdinalIgnoreCase).ThenBy(k => k.Name, StringComparer.OrdinalIgnoreCase))
                list.Add(new AvailablePack(root, libraryName(root), cat, pack, Warning(root, pack)));
        }
        return list;
    }

    /// <summary>
    /// Why a pack's terms may stop it being used in a game for sale (non-commercial, no-derivatives, personal use only,
    /// or no licence recorded), or null. Reads the licence label, the pack's notes and its licence file when that's a
    /// plain file in the library.
    /// </summary>
    public static string? Warning(string libraryRoot, PackInfo pack)
    {
        if (ReadmeScanner.RestrictionIn(pack.Licence) is { } w) return w;
        if (ReadmeScanner.RestrictionIn(pack.Notes) is { } n) return n;
        if (LicenceText(libraryRoot, pack) is { } text && ReadmeScanner.RestrictionIn(text) is { } t) return t;
        if (string.IsNullOrWhiteSpace(pack.Licence) || pack.Licence.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
            return "No licence recorded for this pack: check its terms before using it.";
        return null;
    }

    private static string? LicenceText(string root, PackInfo pack)
    {
        if (string.IsNullOrEmpty(pack.LicenceFile) || pack.LicenceFile.Contains(" › ")) return null; // inside a zip: label only
        try
        {
            var full = Path.GetFullPath(Path.Combine(root, pack.LicenceFile));
            if (!PathSafety.IsInside(full, root)) return null;
            var fi = new FileInfo(full);
            return fi.Exists && fi.Length < 1_000_000 ? File.ReadAllText(full) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    /// <summary>Ids of the library assets the project already has: linked assets and the files copied in with them.</summary>
    public static HashSet<string> SentIds(ProjectManifest m, string library) =>
        m.Links.Where(l => AppSettings.SamePath(l.Library, library))
            .SelectMany(l => l.Copies.Select(c => c.SourceId).Append(l.AssetId))
            .OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The project's "available" catalogue files, under available/: README.md, packs.csv (one row per pack, with licence and
    /// warning) and files/&lt;library&gt;__&lt;pack&gt;.csv (every asset, Sent or Available). Empty when nothing is picked.
    /// </summary>
    public static Dictionary<string, string> Files(ProjectEntry p, ProjectManifest m, Func<string, Catalogue?> catalogueOf, Func<string, string> libraryName)
    {
        var files = new Dictionary<string, string>();
        if (p.Available.Count == 0) return files;
        var packs = Packs(p, catalogueOf, libraryName);
        var packsCsv = new StringBuilder("library,pack_key,pack,vendor,licence,licence_warning,domain,assets,sent,catalogue_file\n");
        var md = new StringBuilder();
        md.AppendLine($"# {p.Name}: assets it can use").AppendLine();
        md.AppendLine("Written by Asset Librarian. Everything in the libraries, vendors and packs linked to this project. These are **lists**, never the files:");
        md.AppendLine("an asset marked `Available` is in the library but not in the project yet, so ask for it to be sent (Asset Librarian > Library > Add to project).");
        md.AppendLine("`Sent` means it is already in the project.").AppendLine();
        md.AppendLine("**Check the licence before using anything.** Packs with a `licence_warning` may not be usable in a game you sell.").AppendLine();
        md.AppendLine("Linked to this project:");
        foreach (var s in p.Available) md.AppendLine("- " + Describe(s, libraryName));
        md.AppendLine().AppendLine("| Pack | Vendor | Licence | Assets | Sent |").AppendLine("|---|---|---|---|---|");
        int total = 0, sentTotal = 0, warned = 0;
        var sentByLib = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ap in packs)
        {
            if (!sentByLib.TryGetValue(ap.Library, out var sent)) sentByLib[ap.Library] = sent = SentIds(m, ap.Library);
            var assets = ap.Catalogue.Assets.Where(a => a.PackKey.Equals(ap.Pack.Key, StringComparison.OrdinalIgnoreCase))
                .OrderBy(a => a.Path, StringComparer.OrdinalIgnoreCase).ThenBy(a => a.InnerPath, StringComparer.OrdinalIgnoreCase).ToList();
            var name = FileName(ap.LibraryName, ap.Pack.Key, used);
            var fs = new StringBuilder("name,kind,ext,status,library,path,inner_path,bytes,licence,licence_warning,tags\n");
            int nSent = 0;
            foreach (var a in assets)
            {
                bool isSent = sent.Contains(a.Id);
                if (isSent) nSent++;
                fs.AppendLine(CatalogueExporter.Csv(a.Name, a.Kind.ToString(), a.Extension, isSent ? "Sent" : "Available", ap.LibraryName,
                    a.Path, a.InnerPath ?? "", a.Size.ToString(), ap.Pack.Licence, ap.Warning ?? "", string.Join(';', a.Tags)));
            }
            files[Folder + "files/" + name] = fs.ToString();
            packsCsv.AppendLine(CatalogueExporter.Csv(ap.LibraryName, ap.Pack.Key, ap.Pack.Name, ap.Pack.Vendor, ap.Pack.Licence, ap.Warning ?? "",
                ap.Pack.Domain, assets.Count.ToString(), nSent.ToString(), "files/" + name));
            var lic = ap.Warning != null ? $"⚠ {Md(ap.Pack.Licence)}: {ap.Warning}" : Md(ap.Pack.Licence);
            md.AppendLine($"| {Md(ap.Pack.Name)} | {Md(ap.Pack.Vendor)} | {lic} | {assets.Count:N0} | {nSent:N0} |");
            total += assets.Count; sentTotal += nSent;
            if (ap.Warning != null) warned++;
        }
        md.AppendLine().AppendLine($"{packs.Count} pack(s), {total:N0} asset(s), {sentTotal:N0} already sent." +
                                   (warned > 0 ? $" ⚠ {warned} pack(s) have a licence warning." : ""));
        md.AppendLine().AppendLine("Files: `packs.csv` (one row per pack) and `files/<library>__<pack>.csv` (every asset in that pack, with `status` Sent or Available).");
        files[Folder + "README.md"] = md.ToString();
        files[Folder + "packs.csv"] = packsCsv.ToString();
        return files;
    }

    public static string Describe(ProjectSource s, Func<string, string> libraryName)
    {
        var lib = libraryName(s.Library);
        if (s.PackKey != null) return $"Pack {s.PackName ?? s.PackKey} (library {lib})";
        if (s.Vendor != null) return $"Everything by {s.Vendor} (library {lib})";
        return $"The whole {lib} library";
    }

    private static string FileName(string library, string packKey, HashSet<string> used)
    {
        static string Safe(string x) => new string(x.Select(c => char.IsLetterOrDigit(c) || c is '-' or '.' ? c : '_').ToArray());
        var s = Safe(library) + "__" + Safe(packKey);
        if (s.Length > 120) s = s[..100] + "_" + Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(library + "/" + packKey)))[..8].ToLowerInvariant();
        var name = s; int i = 2;
        while (!used.Add(name)) name = s + "_" + i++;
        return name + ".csv";
    }

    private static string Md(string s) => s.Replace("|", "\\|");
}
