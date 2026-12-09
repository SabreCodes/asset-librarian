using System.Globalization;
using System.Text;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;

namespace AssetLibrarian.Core.Export;

/// <summary>
/// Writes the catalogue as plain CSV + Markdown (a list of what you have, never the assets themselves) so Claude,
/// or a person, can read it on GitHub. Output: summary.md, packs.csv, files/&lt;pack&gt;.csv, duplicates.csv, README.md.
/// </summary>
public static class CatalogueExporter
{
    public sealed class Extras
    {
        public List<DuplicateGroup>? Duplicates;
        public List<PackOverlap>? Overlaps;
        public List<SharedPackageContent>? Shared;
    }

    /// <summary>Returns the written files as (relative path, content).</summary>
    public static Dictionary<string, string> Build(Catalogue cat, Extras? extras = null)
    {
        var files = new Dictionary<string, string>();
        var packs = cat.Packs.OrderBy(p => p.Domain).ThenBy(p => p.Vendor).ThenBy(p => p.Name).ToList();
        var fileNames = packs.ToDictionary(p => p.Key, p => FileNameFor(p), StringComparer.OrdinalIgnoreCase);

        files["README.md"] = Readme;
        files["summary.md"] = Summary(cat, packs, fileNames, extras);

        var sb = new StringBuilder("key,name,vendor,licence,domain,source_type,files,bytes,catalogue_file,notes\n");
        foreach (var p in packs)
            sb.AppendLine(Csv(p.Key, p.Name, p.Vendor, p.Licence, p.Domain, p.SourceType, p.FileCount.ToString(), p.TotalBytes.ToString(), "files/" + fileNames[p.Key], p.Notes ?? ""));
        files["packs.csv"] = sb.ToString();

        foreach (var g in cat.Assets.GroupBy(a => a.PackKey, StringComparer.OrdinalIgnoreCase))
        {
            var fs = new StringBuilder("path,inner_path,kind,ext,bytes,width,height,seconds,unity_guid,tags\n");
            foreach (var a in g.OrderBy(a => a.Path).ThenBy(a => a.InnerPath))
                fs.AppendLine(Csv(a.Path, a.InnerPath ?? "", a.Kind.ToString(), a.Extension, a.Size.ToString(),
                    a.Width?.ToString() ?? "", a.Height?.ToString() ?? "", a.DurationSeconds?.ToString(CultureInfo.InvariantCulture) ?? "",
                    a.UnityGuid ?? "", string.Join(';', a.Tags)));
            var name = fileNames.TryGetValue(g.Key, out var n) ? n : FileNameFor(new PackInfo { Key = g.Key, Name = g.Key });
            files["files/" + name] = fs.ToString();
        }

        if (extras?.Duplicates != null)
        {
            var ds = new StringBuilder("group,bytes,wasted_bytes,path,inner_path\n");
            int i = 0;
            foreach (var d in extras.Duplicates)
            {
                i++;
                foreach (var m in d.Members) ds.AppendLine(Csv(i.ToString(), d.Size.ToString(), d.WastedBytes.ToString(), m.Path, m.InnerPath ?? ""));
            }
            files["duplicates.csv"] = ds.ToString();
        }
        return files;
    }

    public static void WriteTo(string dir, Dictionary<string, string> files)
    {
        if (Directory.Exists(Path.Combine(dir, "files")))
            foreach (var old in Directory.EnumerateFiles(Path.Combine(dir, "files"), "*.csv")) File.Delete(old); // our own generated output only
        foreach (var (rel, content) in files)
        {
            var full = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content, new UTF8Encoding(false));
        }
    }

    private static string Summary(Catalogue cat, List<PackInfo> packs, Dictionary<string, string> fileNames, Extras? extras)
    {
        var loose = cat.Assets.Where(a => !a.IsInContainer).ToList();
        var sb = new StringBuilder();
        sb.AppendLine("# Asset library summary");
        sb.AppendLine();
        sb.AppendLine($"Scanned: {cat.LastScanUtc:yyyy-MM-dd HH:mm} UTC. Library root: `{cat.LibraryRoot}`");
        sb.AppendLine();
        sb.AppendLine($"- Files on disk: {loose.Count:N0} ({Bytes(loose.Sum(a => a.Size))})");
        sb.AppendLine($"- Items inside .unitypackage / zip files: {cat.Assets.Count(a => a.IsInContainer):N0}");
        sb.AppendLine($"- Packs: {packs.Count}");
        sb.AppendLine();
        sb.AppendLine("## By kind (files on disk + inside packages)");
        sb.AppendLine();
        sb.AppendLine("| Kind | Count | Size |");
        sb.AppendLine("|---|---:|---:|");
        foreach (var g in cat.Assets.GroupBy(a => a.Kind).OrderByDescending(g => g.Count()))
            sb.AppendLine($"| {g.Key} | {g.Count():N0} | {Bytes(g.Sum(a => a.Size))} |");
        sb.AppendLine();
        sb.AppendLine("## Packs");
        sb.AppendLine();
        sb.AppendLine("| Domain | Vendor | Pack | Licence | Type | Files | Size | Details |");
        sb.AppendLine("|---|---|---|---|---|---:|---:|---|");
        foreach (var p in packs)
            sb.AppendLine($"| {p.Domain} | {Md(p.Vendor)} | {Md(p.Name)} | {Md(p.Licence)} | {p.SourceType} | {p.FileCount:N0} | {Bytes(p.TotalBytes)} | [csv](files/{Uri.EscapeDataString(fileNames[p.Key])}) |");

        if (extras?.Overlaps is { Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine("## Packs that overlap (source files vs .unitypackage)");
            sb.AppendLine();
            foreach (var o in extras.Overlaps)
                sb.AppendLine($"- **{Md(o.A.Name)}** ↔ **{Md(o.B.Name)}**: {o.SharedFiles} shared files. {Md(o.Recommendation)}");
        }
        if (extras?.Shared is { Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine("## Content repeated inside several .unitypackages (same Unity GUIDs, import once)");
            sb.AppendLine();
            foreach (var s in extras.Shared.Take(30))
                sb.AppendLine($"- `{s.InnerFolder}`: {s.Files:N0} files, {Bytes(s.Bytes)}, in {s.Packages.Count} packages");
        }
        if (extras?.Duplicates is { Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine($"## Exact duplicates: {extras.Duplicates.Count:N0} groups, {Bytes(extras.Duplicates.Sum(d => d.WastedBytes))} reclaimable (see duplicates.csv)");
        }
        return sb.ToString();
    }

    private const string Readme = """
        # Asset catalogue

        Generated by Asset Librarian. This branch holds a **list** of the assets in the library, never the asset files.

        - `summary.md`: totals, every pack with vendor and licence, overlaps and duplicates.
        - `packs.csv`: one row per pack.
        - `files/<pack>.csv`: every file in a pack. Rows with `inner_path` are inside a .unitypackage or zip.
        - `duplicates.csv`: identical files (same SHA-256 or zip CRC32).

        ## Suggesting deletions

        Write a delete list and import it in the app (Library > Import delete list). Format, one per line:

            path,reason
            FX/Some Pack/file.wav,duplicate of Audio/...

        Paths are relative to the library root, exactly as in the `path` column. The app only ever moves listed files to
        `_ToDelete/` after the user ticks them; permanent deletion is a separate step that needs a typed confirmation.
        """;

    private static string FileNameFor(PackInfo p)
    {
        var s = new string(p.Key.Select(c => char.IsLetterOrDigit(c) || c is '-' or '.' ? c : '_').ToArray());
        if (s.Length > 120) s = s[..100] + "_" + Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(p.Key)))[..8].ToLowerInvariant();
        return s + ".csv";
    }

    private static string Md(string s) => s.Replace("|", "\\|");

    public static string Bytes(long b) => b switch
    {
        >= 1L << 40 => $"{b / (double)(1L << 40):0.##} TB",
        >= 1L << 30 => $"{b / (double)(1L << 30):0.##} GB",
        >= 1L << 20 => $"{b / (double)(1L << 20):0.#} MB",
        >= 1L << 10 => $"{b / 1024.0:0} KB",
        _ => $"{b} B",
    };

    internal static string Csv(params string[] fields) =>
        string.Join(',', fields.Select(f => f.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + f.Replace("\"", "\"\"") + "\"" : f));
}
