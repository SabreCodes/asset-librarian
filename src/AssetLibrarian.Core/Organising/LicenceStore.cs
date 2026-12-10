using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Scanning;

namespace AssetLibrarian.Core.Organising;

/// <summary>A licence you can pick when a pack came without one.</summary>
/// <param name="Resource">The SPDX id of the official text shipped with the app (e.g. "CC0-1.0"), or null.</param>
/// <param name="Url">The official page for the licence or store terms.</param>
/// <param name="Commercial">False for terms that don't allow use in a game you sell.</param>
public sealed record LicenceTemplate(string Label, string? Vendor, string Summary, string? Resource = null, string? Url = null, bool Commercial = true);

/// <summary>
/// The library's _Licenses folder: one copy of each licence text, linked to the files it covers.
/// Writing here never overwrites: identical text reuses the existing file, a different text gets a new name.
/// </summary>
public static partial class LicenceStore
{
    // Store terms are never summarised here: they change, so the app points at the official page instead.
    public static readonly LicenceTemplate[] Templates =
    {
        new("CC0 (public domain)", null, "Creative Commons CC0 1.0: the creator waived their rights. The app saves the official CC0 text.", "CC0-1.0", "https://creativecommons.org/publicdomain/zero/1.0/"),
        new("CC BY 4.0 (credit needed)", null, "Creative Commons Attribution 4.0: you must credit the creator. The app saves the official licence text.", "CC-BY-4.0", "https://creativecommons.org/licenses/by/4.0/"),
        new("CC BY 3.0 (credit needed)", null, "Creative Commons Attribution 3.0 Unported: you must credit the creator. The app saves the official licence text.", "CC-BY-3.0", "https://creativecommons.org/licenses/by/3.0/"),
        new("CC BY-SA 4.0 (credit, share alike)", null, "Creative Commons Attribution-ShareAlike 4.0: credit the creator, and changed versions must be shared under the same licence. The app saves the official licence text.", "CC-BY-SA-4.0", "https://creativecommons.org/licenses/by-sa/4.0/"),
        new("CC BY-SA 3.0 (credit, share alike)", null, "Creative Commons Attribution-ShareAlike 3.0 Unported: credit the creator, and changed versions must be shared under the same licence. The app saves the official licence text.", "CC-BY-SA-3.0", "https://creativecommons.org/licenses/by-sa/3.0/"),
        new("MIT", null, "MIT License. The app saves the standard MIT text; the pack's own copy names the copyright holder, so keep that one if it has it.", "MIT", "https://opensource.org/license/mit"),
        new("Unity Asset Store EULA", "Unity Asset Store", "Bought on the Unity Asset Store. The official terms are on Unity's site; the app saves a link to them.", null, "https://unity.com/legal/as-terms"),
        new("Synty EULA", "Synty", "Bought from Synty. The official licences are on Synty's site; the app saves a link to them.", null, "https://syntystore.com/pages/licences-overview"),
        new("Fab licence", null, "Bought or claimed on Fab. The official licence documents are on Fab's site; the app saves a link to them.", null, "https://fab.com/legal"),
        new("Sonniss GDC licence", "Sonniss", "Sonniss bundles come with their own licence PDF. If you still have it, use \"Pick a licence file\" instead."),
        new("Bought / custom licence", null, "A licence from the seller. Write where you got it and what it allows in the notes."),
    };

    public static LicenceTemplate? Template(string? label) => Templates.FirstOrDefault(x => x.Label == label);

    /// <summary>The official licence text shipped with the app, unchanged, or null.</summary>
    public static string? OfficialText(string resource)
    {
        using var s = typeof(LicenceStore).Assembly.GetManifestResourceStream($"licence.{resource}.txt");
        if (s == null) return null;
        using var r = new StreamReader(s, Encoding.UTF8);
        return r.ReadToEnd();
    }

    /// <summary>Licence-looking file names (not readmes: those rarely hold the licence alone).</summary>
    public static bool IsLicenceName(string fileName) => LicenceName().IsMatch(System.IO.Path.GetFileNameWithoutExtension(fileName))
        && System.IO.Path.GetExtension(fileName).ToLowerInvariant() is ".txt" or ".md" or ".rtf" or ".pdf" or ".html" or ".htm" or "";

    [GeneratedRegex(@"licen[cs]e|\beula\b|terms[ _-]?of[ _-]?(use|service)|\bcopying\b", RegexOptions.IgnoreCase)]
    private static partial Regex LicenceName();

    /// <summary>
    /// The text written for a licence you confirmed by hand. For licences the app ships (CC0, CC BY, CC BY-SA, MIT)
    /// it's the official text, unchanged, under a one-line header: the same for every pack, so _Licenses keeps it once.
    /// For store licences it's a link to the official terms (never a summary of them), plus your notes.
    /// </summary>
    public static string BuildText(string label, string? vendor, string? notes, string packName, DateTime when)
    {
        var t = Template(label);
        var sb = new StringBuilder();
        if (t?.Resource is { } res && OfficialText(res) is { } official && string.IsNullOrWhiteSpace(notes))
        {
            sb.AppendLine($"Asset Librarian licence: {label}");
            sb.AppendLine($"Official page: {t.Url}");
            sb.AppendLine("The official licence text follows, unchanged.");
            sb.AppendLine(new string('-', 72));
            sb.Append(official);
            return sb.ToString();
        }
        sb.AppendLine($"Asset Librarian licence: {label}");
        if (!string.IsNullOrWhiteSpace(vendor)) sb.AppendLine($"Asset Librarian vendor: {vendor.Trim()}");
        sb.AppendLine();
        sb.AppendLine($"Licence: {label}");
        if (t?.Url != null) sb.AppendLine($"Official terms: {t.Url}");
        if (t?.Resource == null && t != null) sb.AppendLine(t.Summary);
        if (!string.IsNullOrWhiteSpace(notes)) { sb.AppendLine(); sb.AppendLine("Notes: " + notes.Trim()); }
        sb.AppendLine();
        // No pack name or date here: the same licence must give the same text, so _Licenses keeps one copy and links
        // every pack to it (the catalogue records which packs it covers). Older versions named the pack on this line,
        // which made a new copy per pack; SameLicence ignores that line so those copies still match.
        sb.AppendLine("This file was made by Asset Librarian because a pack came without a licence file.");
        sb.AppendLine("You confirmed that the assets are under the licence above. Keep the seller's own licence or receipt as proof.");
        if (t?.Resource is { } r2 && OfficialText(r2) is { } text)
        {
            sb.AppendLine(new string('-', 72));
            sb.Append(text);
        }
        return sb.ToString();
    }

    /// <summary>
    /// Saves licence bytes into _Licenses and returns the library path. The same licence already there is reused
    /// (see <see cref="ContentKey"/>), so each licence is kept once however many packs it covers.
    /// </summary>
    public static string Store(LibraryPaths paths, byte[] content, string fileName)
    {
        var dir = System.IO.Path.Combine(paths.Root, PackDetector.LicensesFolder);
        Directory.CreateDirectory(dir);
        if (FindSame(paths, content, fileName) is { } existing) return existing;
        var safe = OrganisePlanner.Safe(fileName);
        var stem = System.IO.Path.GetFileNameWithoutExtension(safe);
        var ext = System.IO.Path.GetExtension(safe);
        if (ext.Length == 0) ext = ".txt";
        var name = stem + ext;
        for (int i = 2; File.Exists(System.IO.Path.Combine(dir, name)); i++) name = $"{stem} ({i}){ext}";
        // CreateNew: never overwrite anything, even if a file appears between the check and the write.
        using (var fs = new FileStream(System.IO.Path.Combine(dir, name), FileMode.CreateNew, FileAccess.Write))
            fs.Write(content);
        return $"{PackDetector.LicensesFolder}/{name}";
    }

    /// <summary>The library path of a licence in _Licenses that is the same as <paramref name="content"/>, or null.</summary>
    public static string? FindSame(LibraryPaths paths, byte[] content, string fileName)
    {
        var dir = System.IO.Path.Combine(paths.Root, PackDetector.LicensesFolder);
        if (!Directory.Exists(dir)) return null;
        var key = ContentKey(content, fileName);
        // Plain names first ("Synty EULA licence.txt" before "Synty EULA licence (2).txt"), so the original is the one reused.
        foreach (var f in Directory.EnumerateFiles(dir).OrderBy(f => KeepOrder(System.IO.Path.GetFileName(f))))
        {
            try
            {
                if (new FileInfo(f).Length > MaxCompareBytes) continue;
                if (ContentKey(File.ReadAllBytes(f), f) == key) return $"{PackDetector.LicensesFolder}/{System.IO.Path.GetFileName(f)}";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    private const long MaxCompareBytes = 50L * 1024 * 1024;

    /// <summary>Sort key that puts the plain name before numbered copies, then shorter names, then alphabetical.</summary>
    internal static (int, int, string) KeepOrder(string fileName)
    {
        var stem = System.IO.Path.GetFileNameWithoutExtension(fileName);
        return (CopyNumber().IsMatch(stem) ? 1 : 0, fileName.Length, fileName.ToLowerInvariant());
    }

    [GeneratedRegex(@" \(\d+\)$")]
    private static partial Regex CopyNumber();

    /// <summary>
    /// What makes two licence files "the same licence": identical bytes, or, for plain-text files, identical text once
    /// line endings, a byte-order mark and spaces at line ends are ignored. In files Asset Librarian wrote itself, the
    /// "This file was made by Asset Librarian..." line is ignored too (older versions put the pack name and date there).
    /// Wording is never ignored: two licences that say different things are always kept apart.
    /// </summary>
    public static string ContentKey(byte[] content, string fileName)
    {
        var ext = System.IO.Path.GetExtension(fileName).ToLowerInvariant();
        if (ext is ".txt" or ".md" or "")
        {
            string? text = null;
            try { text = Strict.GetString(content); } catch (DecoderFallbackException) { }
            if (text != null)
            {
                if (text.Length > 0 && text[0] == '\uFEFF') text = text[1..];
                var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select(l => l.TrimEnd());
                if (text.StartsWith("Asset Librarian licence:", StringComparison.Ordinal))
                    lines = lines.Where(l => !MadeByLine().IsMatch(l));
                var norm = string.Join("\n", lines).TrimEnd();
                return "t:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(norm)));
            }
        }
        return "b:" + Convert.ToHexString(SHA256.HashData(content));
    }

    // Throws on bytes that aren't valid UTF-8, so two different non-UTF-8 texts can't look the same.
    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    [GeneratedRegex(@"^This file was made by Asset Librarian( on \d{4}-\d{2}-\d{2})?( because .* came without a licence file)?\.$")]
    private static partial Regex MadeByLine();

    /// <summary>Records that <paramref name="licenceFile"/> covers <paramref name="members"/> (merging with an existing link).</summary>
    public static LicenceLink Link(Catalogue cat, string licenceFile, string label, string? vendor, IEnumerable<string> members)
    {
        // One link per file, licence and vendor: a shared CC0 text must not hand one author's name to another's packs.
        var link = cat.LicenceLinks.FirstOrDefault(l => l.File.Equals(licenceFile, StringComparison.OrdinalIgnoreCase) && l.Label == label
                                                         && string.Equals(l.Vendor ?? "", vendor ?? "", StringComparison.OrdinalIgnoreCase));
        if (link == null) cat.LicenceLinks.Add(link = new LicenceLink { File = licenceFile, Label = label, Vendor = vendor });
        var have = new HashSet<string>(link.Members, StringComparer.OrdinalIgnoreCase);
        foreach (var m in members) if (have.Add(m)) link.Members.Add(m);
        return link;
    }
}
