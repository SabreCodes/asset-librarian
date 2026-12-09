using System.Text.Json;
using AssetLibrarian.Core.Model;

namespace AssetLibrarian.Core.Import;

/// <summary>
/// Single files picked for import (a .wav, an .fbx, a .unitypackage...) handled like a pack: a small list file in the
/// app's scratch folder names them, and the import review reads it like an archive. The files themselves are copied
/// into the library when imported; the originals are never changed.
/// </summary>
public static class LooseFiles
{
    public const string Extension = ".loosefiles.json";

    private sealed class ListFile
    {
        public string Name { get; set; } = "";
        public Dictionary<string, string> Files { get; set; } = new();
    }

    public static bool IsLoose(string? path) => path != null && path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>Writes the list for <paramref name="files"/> and returns its path. Same-named files get their folder in front.</summary>
    public static string Create(string name, IReadOnlyList<string> files, string scratchDir)
    {
        Directory.CreateDirectory(scratchDir);
        var list = new ListFile { Name = name };
        var dupes = files.GroupBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var key = Path.GetFileName(f);
            if (dupes.Contains(key)) key = $"{Path.GetFileName(Path.GetDirectoryName(f)) ?? "folder"}/{key}";
            for (int i = 2; list.Files.ContainsKey(key); i++) key = $"{Path.GetFileNameWithoutExtension(key)} ({i}){Path.GetExtension(key)}";
            list.Files[key] = Path.GetFullPath(f);
        }
        var path = Path.Combine(scratchDir, Guid.NewGuid().ToString("N")[..10] + Extension);
        File.WriteAllText(path, JsonSerializer.Serialize(list));
        return path;
    }

    /// <summary>Entry path → the real file.</summary>
    public static Dictionary<string, string> Map(string listPath) =>
        new(JsonSerializer.Deserialize<ListFile>(File.ReadAllText(listPath))?.Files ?? new(), StringComparer.Ordinal);

    public static string NameOf(string listPath) => JsonSerializer.Deserialize<ListFile>(File.ReadAllText(listPath))?.Name ?? "Pack";

    /// <summary>How to split picked files into packs: one pack per file, or all in one.</summary>
    public static List<List<string>> Split(IReadOnlyList<string> files, bool onePack) =>
        onePack ? new() { files.ToList() } : files.Select(f => new List<string> { f }).ToList();

    /// <summary>A name for a pack made from loose files: the shared folder name, or the single file's name.</summary>
    public static string SuggestName(IReadOnlyList<string> files)
    {
        if (files.Count == 1) return Scanning.PackDetector.NiceName(Path.GetFileNameWithoutExtension(files[0]));
        var dirs = files.Select(f => Path.GetFileName(Path.GetDirectoryName(f)) ?? "").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return dirs.Count == 1 && dirs[0].Length > 0 ? Scanning.PackDetector.NiceName(dirs[0]) : "New pack";
    }


    /// <summary>A pack's files in its own folder, split into path parts. Unity packages (kept in their own top folder)
    /// don't count, and a kept-source file counts as being in the pack folder above its "_Source" folder.</summary>
    private static List<string[]>? FolderParts(ImportedPack p)
    {
        var dirs = p.Files.Where(f => !f.StartsWith(Scanning.PackDetector.UnityPackagesFolder + "/", StringComparison.OrdinalIgnoreCase))
            .Select(f =>
            {
                var parts = f.Split('/');
                int src = Array.FindIndex(parts, x => x.Equals("_Source", StringComparison.OrdinalIgnoreCase));
                return src > 0 ? parts.Take(src).Append("_").ToArray() : parts; // "_" stands in for a file at the pack root
            }).ToList();
        return dirs.Count == 0 ? null : dirs;
    }

    /// <summary>True when loose files can be added to this pack (it has its own folder in the library).</summary>
    public static bool CanAddTo(ImportedPack p) => FolderParts(p) is { } d && d[0].Length > 1;

    /// <summary>
    /// Points a review at a pack imported before: same name, author, place, tags and licence, files go in its folder.
    /// Returns false when the pack's folder can't be worked out (e.g. it only had Unity packages).
    /// </summary>
    public static bool UseExistingPack(PackReview r, ImportedPack p, LibraryPaths paths)
    {
        if (FolderParts(p) is not { } dirs) return false;
        var common = dirs[0].Take(dirs[0].Length - 1).ToList();
        foreach (var d in dirs.Skip(1))
        {
            int n = 0;
            while (n < common.Count && n < d.Length - 1 && common[n].Equals(d[n], StringComparison.OrdinalIgnoreCase)) n++;
            common = common.Take(n).ToList();
        }
        // Domain/Author/Pack at least, so files never land loose in a top folder.
        if (common.Count < 3) common = dirs[0].Take(Math.Min(3, dirs[0].Length - 1)).ToList();
        if (common.Count == 0) return false;
        r.ExistingPackId = p.Id;
        r.ExistingFolder = string.Join('/', common);
        r.Name = p.Name; r.Vendor = p.Vendor; r.Origin = p.Origin; r.Domain = common[0];
        r.Tags = Model.Tags.WithCredits(p.Tags.Concat(r.Tags).Distinct(StringComparer.OrdinalIgnoreCase), p.Vendor, p.Origin);
        if (p.LicenceFile != null && File.Exists(paths.Full(p.LicenceFile))) r.LicenceFromFile = paths.Full(p.LicenceFile);
        r.Licence = p.Licence;
        return true;
    }
}
