using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using AssetLibrarian.Core.Model;

namespace AssetLibrarian.Core.Projects;

/// <summary>The project a list file is for. It only gives names: the folder comes from the projects set up in the app.</summary>
public sealed class ImportListProject
{
    public string Name { get; set; } = "";
    public List<string>? AlsoKnownAs { get; set; }
    public string? Engine { get; set; }
    public List<string>? UnityPackagesNeeded { get; set; }
    public string? Notes { get; set; }
}

public sealed class ImportListGroup
{
    public string Id { get; set; } = "";
    public string? Name { get; set; }
    public bool Enabled { get; set; } = true;
    public string? About { get; set; }
}

public sealed class ImportListFile
{
    /// <summary>In a unitypackage: the path in the project (Assets/...). Otherwise: the path in the archive, or under the archive folder for a loose file.</summary>
    public string Path { get; set; } = "";
    /// <summary>Where an archive or loose file goes in the project.</summary>
    public string? To { get; set; }
    public string? Guid { get; set; }
    public long? Size { get; set; }
    public string? Role { get; set; }
    public List<string>? Groups { get; set; }

    /// <summary>Path in the project, with forward slashes.</summary>
    [JsonIgnore] public string Target => (To ?? Path).Replace('\\', '/');
}

public sealed class ImportListSource
{
    public string Name { get; set; } = "";
    /// <summary>"unitypackage", "archive" or "loose".</summary>
    public string Kind { get; set; } = "";
    /// <summary>The chain of archives to open, starting from the archive folder. Empty for loose files.</summary>
    public List<string>? Container { get; set; }
    public string? Note { get; set; }
    public List<ImportListFile> Files { get; set; } = new();

    [JsonIgnore] public bool IsUnityPackage => Kind.Equals("unitypackage", StringComparison.OrdinalIgnoreCase);
    [JsonIgnore] public bool IsLoose => Kind.Equals("loose", StringComparison.OrdinalIgnoreCase);
    [JsonIgnore] public IReadOnlyList<string> Chain => Container ?? (IReadOnlyList<string>)Array.Empty<string>();
    /// <summary>What a project link remembers the source by.</summary>
    [JsonIgnore] public string Key => IsLoose ? "loose › " + Name : string.Join(" › ", Chain);
}

/// <summary>
/// A JSON list of files to send from original archives straight into a project ("asset-librarian-project-import").
/// Reading one never touches the archives or the project.
/// </summary>
public sealed class ProjectImportList
{
    public const string FormatName = "asset-librarian-project-import";
    public const int SupportedVersion = 1;

    public string? Format { get; set; }
    public int FormatVersion { get; set; }
    public ImportListProject? Project { get; set; }
    /// <summary>Several projects that all get the files (instead of, or as well as, <see cref="Project"/>).</summary>
    public List<ImportListProject>? Projects { get; set; }
    public string? ArchiveRoot { get; set; }
    public List<ImportListGroup> Groups { get; set; } = new();
    public List<ImportListSource> Sources { get; set; } = new();

    /// <summary>Entries that can't be used, and why. They're left out of <see cref="Sources"/>.</summary>
    [JsonIgnore] public List<string> Problems { get; } = new();

    [JsonIgnore]
    public IReadOnlyList<ImportListProject> AllProjects =>
        (Project == null ? Enumerable.Empty<ImportListProject>() : new[] { Project }).Concat(Projects ?? new()).Where(p => p != null)
        .DistinctBy(p => Norm(p.Name)).ToList();

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true, AllowTrailingCommas = true, ReadCommentHandling = JsonCommentHandling.Skip,
    };

    public static ProjectImportList Load(string file) => Parse(File.ReadAllText(file));

    /// <summary>Reads and checks a list. Throws <see cref="InvalidDataException"/> with a plain message when it isn't one.</summary>
    public static ProjectImportList Parse(string json)
    {
        ProjectImportList? list;
        try { list = JsonSerializer.Deserialize<ProjectImportList>(json, Options); }
        catch (JsonException e)
        {
            throw new InvalidDataException($"The file isn't valid JSON, or a value has the wrong type{(e.LineNumber is { } n ? $" (line {n + 1})" : "")}.");
        }
        if (list?.Format != FormatName) throw new InvalidDataException($"This isn't a project import list: \"format\" should be \"{FormatName}\".");
        if (list.FormatVersion != SupportedVersion)
            throw new InvalidDataException($"This list uses format version {list.FormatVersion}. This version of the app reads version {SupportedVersion}.");
        list.Clean();
        return list;
    }

    private void Clean()
    {
        Groups = (Groups ?? new()).Where(g => !string.IsNullOrWhiteSpace(g?.Id)).DistinctBy(g => g.Id, StringComparer.OrdinalIgnoreCase).ToList();
        var good = new List<ImportListSource>();
        foreach (var s in (Sources ?? new()).Where(s => s != null))
        {
            s.Kind ??= "";
            if (string.IsNullOrWhiteSpace(s.Name)) s.Name = s.Chain.LastOrDefault() ?? "Loose files";
            s.Container = s.Chain.Select(c => (c ?? "").Replace('\\', '/')).ToList();
            if (!s.IsUnityPackage && !s.IsLoose && !s.Kind.Equals("archive", StringComparison.OrdinalIgnoreCase))
            { Problems.Add($"{s.Name}: unknown kind \"{s.Kind}\""); continue; }
            if (s.IsLoose ? s.Chain.Count > 0 : s.Chain.Count == 0 || s.Chain.Any(string.IsNullOrWhiteSpace))
            { Problems.Add($"{s.Name}: its \"container\" doesn't fit the kind \"{s.Kind}\""); continue; }
            var files = new List<ImportListFile>();
            foreach (var f in (s.Files ?? new()).Where(f => f != null))
            {
                f.Path = (f.Path ?? "").Replace('\\', '/');
                if (f.Path.StartsWith("./", StringComparison.Ordinal)) f.Path = f.Path[2..];
                var why = f.Path.Length == 0 ? "has no path"
                    : s.IsUnityPackage && (f.Guid == null || !GuidPattern.IsMatch(f.Guid)) ? "has no valid guid"
                    : !s.IsUnityPackage && string.IsNullOrWhiteSpace(f.To) ? "has no \"to\" path"
                    : s.IsUnityPackage && !f.Target.StartsWith("Assets/", StringComparison.Ordinal) ? "doesn't go into Assets/"
                    : !SafeTarget(f.Target) ? "goes somewhere the app won't write" : null;
                if (why != null) Problems.Add($"{s.Name}: {(f.Path.Length > 0 ? f.Path : "a file")} {why}");
                else files.Add(f);
            }
            s.Files = files;
            if (files.Count > 0) good.Add(s);
        }
        Sources = good;
    }

    private static readonly Regex GuidPattern = new("^[0-9a-fA-F]{32}$", RegexOptions.CultureInvariant);
    private static readonly Regex DeviceName = new(@"^(con|prn|aux|nul|com\d|lpt\d)(\..*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
        { "Library", "ProjectSettings", "Packages", "Temp", "Logs", "Obj", "UserSettings" };

    /// <summary>
    /// True when a list may put a file at this project path: inside a folder of the project, never in Unity's own folders
    /// (settings, packages, caches) or a hidden one such as .git, and with a name Windows can hold.
    /// </summary>
    public static bool SafeTarget(string rel)
    {
        var parts = rel.Split('/');
        if (parts.Length < 2 || Reserved.Contains(parts[0]) || rel.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) return false;
        return parts.All(p => p.Length > 0 && p[0] != '.' && p[^1] is not ('.' or ' ')
                              && !p.Any(c => c < 32 || "<>:\"|?*\\".Contains(c)) && !DeviceName.IsMatch(p));
    }

    /// <summary>The groups switched on in the file. A file is sent when one of its groups is on (or it names no group).</summary>
    public HashSet<string> DefaultGroups() => Groups.Where(g => g.Enabled).Select(g => g.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static bool IsSelected(ImportListFile f, IReadOnlySet<string> groups) => f.Groups is not { Count: > 0 } || f.Groups.Any(groups.Contains);

    /// <summary>The app's Unity project a listed project means, by name or other name (spaces, dashes and capitals ignored), or null when
    /// none or several fit.</summary>
    public static ProjectEntry? Match(ImportListProject wanted, IEnumerable<ProjectEntry> projects)
    {
        var names = (wanted.AlsoKnownAs ?? new()).Append(wanted.Name).Select(Norm).Where(n => n.Length > 0).ToHashSet();
        var hits = projects.Where(p => p.UnityPath != null && p.App == ProjectApp.Unity)
            .Where(p => names.Contains(Norm(p.Name)) || names.Contains(Norm(LibraryEntry.DefaultName(p.UnityPath!)))).ToList();
        return hits.Count == 1 ? hits[0] : null;
    }

    internal static string Norm(string? s) => new((s ?? "").Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
