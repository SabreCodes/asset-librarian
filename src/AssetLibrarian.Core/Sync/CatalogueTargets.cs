using System.Text;
using AssetLibrarian.Core.Export;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Projects;
using AssetLibrarian.Core.Scanning;

namespace AssetLibrarian.Core.Sync;

/// <summary>One commit: these files into this repo's catalogue branch. Only <see cref="Folders"/> are replaced
/// (null: the whole branch is this upload's).</summary>
public sealed record CatalogueUpload(string Owner, string Repo, List<string>? Folders, Dictionary<string, string> Files, string Label);

/// <summary>
/// Where the AI catalogue goes. The master repo holds every library (libraries/&lt;name&gt;/) and the projects that
/// have no repo of their own (projects/&lt;name&gt;/). A project with its own GitHub repo gets its catalogue there,
/// on the catalogue branch. Nothing is uploaded anywhere else.
/// </summary>
public static class CatalogueTargets
{
    public static string Folder(string name) => Organising.OrganisePlanner.Safe(name).Replace(' ', '-') + "/";

    /// <summary>"owner/repo" split, or null when it isn't one.</summary>
    public static (string Owner, string Repo)? Split(string? ownerRepo)
    {
        var parts = (ownerRepo ?? "").Trim().Trim('/').Split('/');
        return parts.Length == 2 && parts[0].Length > 0 && parts[1].Length > 0 ? (parts[0], parts[1]) : null;
    }

    public static List<CatalogueUpload> Plan(AppSettings s,
        IEnumerable<(string Name, Dictionary<string, string> Files)> libraries,
        IEnumerable<(ProjectEntry Project, Dictionary<string, string> Files)> projects)
    {
        var list = new List<CatalogueUpload>();
        bool master = s.GitHubOwner.Length > 0 && s.GitHubRepo.Length > 0;
        var libs = libraries.ToList();
        var projs = projects.Where(p => p.Project.InCatalogue).ToList();
        if (master)
        {
            var files = new Dictionary<string, string>();
            foreach (var (name, f) in libs) Add(files, "libraries/" + Folder(name), f);
            var here = projs.Where(p => Split(p.Project.CatalogueRepo) == null).ToList();
            foreach (var (p, f) in here) Add(files, "projects/" + Folder(p.Name), f);
            // A map of the branch for whoever reads it.
            files["README.md"] = MasterReadme(libs.Select(l => l.Name), projs.Select(p => p.Project));
            // The app owns all of libraries/ and projects/ here, so a library or project that is removed, left out or
            // moved to its own repo drops out of the master repo too. Anything else on the branch is left alone.
            list.Add(new(s.GitHubOwner, s.GitHubRepo, new List<string> { "libraries/", "projects/" }, files, $"{libs.Count} library(ies), {here.Count} project(s)"));
        }
        foreach (var (p, files) in projs)
            if (Split(p.CatalogueRepo) is { } r) list.Add(new(r.Owner, r.Repo, null, files, "project " + p.Name));
        return list;
    }

    private static void Add(Dictionary<string, string> into, string folder, Dictionary<string, string> files)
    {
        foreach (var (k, v) in files) into[folder + k] = v;
    }

    public static string MasterReadme(IEnumerable<string> libraries, IEnumerable<ProjectEntry> projects)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Asset catalogue").AppendLine();
        sb.AppendLine("Written by Asset Librarian: **lists** of assets (names, sizes, packs, licences), never the asset files.").AppendLine();
        sb.AppendLine("## Libraries (everything you have)").AppendLine();
        foreach (var l in libraries) sb.AppendLine($"- [{l}](libraries/{Folder(l)}summary.md)");
        sb.AppendLine().AppendLine("## Projects (what each project uses, and what it can use)").AppendLine();
        foreach (var p in projects)
            sb.AppendLine(Split(p.CatalogueRepo) is { } r ? $"- {p.Name}: in its own repo, {r.Owner}/{r.Repo} (same branch name)" : $"- [{p.Name}](projects/{Folder(p.Name)}README.md)");
        sb.AppendLine().AppendLine("To check whether an asset is already owned, search the libraries' `files/*.csv` and `packs.csv`.");
        return sb.ToString();
    }

    /// <summary>A project's catalogue: every linked asset with its library, pack, licence and the files in the project, plus
    /// (in available/) everything in the libraries, vendors and packs picked for it, which needs nothing copied in.</summary>
    public static Dictionary<string, string> ProjectFiles(ProjectEntry p, ProjectManifest m, Func<string, Catalogue?> catalogueOf, Func<string, string>? libraryName = null)
    {
        libraryName ??= LibraryEntry.DefaultName;
        var csv = new StringBuilder();
        csv.AppendLine("name,kind,library,library_path,inner_path,pack,vendor,licence,colours,files_in_project");
        var md = new StringBuilder();
        md.AppendLine($"# {p.Name}: assets in use").AppendLine();
        md.AppendLine("Written by Asset Librarian. The assets this project uses (linked from the asset library), never the files themselves.").AppendLine();
        md.AppendLine("| Asset | Kind | Pack | Licence | Files in project |").AppendLine("|---|---|---|---|---|");
        foreach (var l in m.Links.OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase))
        {
            var cat = catalogueOf(l.Library);
            var a = cat == null ? null : ProjectSync.Resolve(l, cat);
            var pack = cat == null ? null : l.IsPack ? cat.PackIndex().GetValueOrDefault(l.PackKey!) : a == null ? null : cat.PackIndex().GetValueOrDefault(a.PackKey);
            var copies = l.Copies.Where(c => !c.Rel.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)).Select(c => c.Rel).ToList();
            var libName = LibraryEntry.DefaultName(l.Library);
            var kind = l.IsPack ? "WholePack" : l.IsImport ? "FromList" : l.Kind.ToString();
            // Files sent from a JSON list have no library pack: the source's own name and licence stand in.
            var packName = pack?.Name ?? (l.IsImport ? l.Name : null);
            var licence = pack?.Licence ?? l.Licence;
            csv.AppendLine(CatalogueExporter.Csv(l.Name, kind, libName, l.AssetPath, l.InnerPath ?? "", packName ?? "", pack?.Vendor ?? "",
                licence ?? "", l.Colours == null ? "" : string.Join(";", l.Colours), string.Join(";", copies)));
            md.AppendLine($"| {l.Name} | {kind} | {packName ?? "?"} | {licence ?? "?"} | {copies.Count} |");
        }
        md.AppendLine().AppendLine($"{m.Links.Count} linked asset(s). Full details per asset: `assets.csv`.");
        var available = ProjectAvailability.Files(p, m, catalogueOf, libraryName);
        md.AppendLine().AppendLine(available.Count > 0
            ? "## Can use\n\nThis project can also use more from the asset library without it being copied in first: see [available/README.md](available/README.md)."
            : "No libraries or packs are linked as available to this project, so this list only shows what's already in it.");
        var files = new Dictionary<string, string> { ["README.md"] = md.ToString(), ["assets.csv"] = csv.ToString() };
        foreach (var (k, v) in available) files[k] = v;
        return files;
    }
}
