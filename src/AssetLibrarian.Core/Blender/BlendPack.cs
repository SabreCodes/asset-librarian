using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AssetLibrarian.Core.Blender;

/// <summary>One top-level object (with its children) found in a .blend.</summary>
public sealed class BlendPart
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<string> Objects { get; set; } = new();
    public string? Collection { get; set; }
    public double[]? BboxMin { get; set; }
    public double[]? BboxMax { get; set; }
    public string? Shape { get; set; }
    public List<string> Images { get; set; } = new();
    public List<string> Materials { get; set; } = new();
    public int Vertices { get; set; }
    /// <summary>Same mesh whatever part of the texture it shows (parts sharing it may be colours on one sheet).</summary>
    public string? Geometry { get; set; }
    /// <summary>UV box (min u, min v, max u, max v) of the part.</summary>
    public double[]? UvBox { get; set; }
    /// <summary>OBJ of this part for thumbnails, relative to the analysis folder.</summary>
    public string? File { get; set; }

    public double Volume => BboxMin == null || BboxMax == null ? 0 : Math.Max(1e-9, (BboxMax[0] - BboxMin[0]) * (BboxMax[1] - BboxMin[1]) * Math.Max(1e-3, BboxMax[2] - BboxMin[2]));
}

public sealed class BlendImage
{
    public string Name { get; set; } = "";
    /// <summary>Image written out by the analysis (packed images unpacked), relative to images/.</summary>
    public string? File { get; set; }
    public bool Packed { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    /// <summary>True if a material actually uses it. Unlinked images are often the textures that "went missing".</summary>
    public bool Linked { get; set; }
}

public sealed class BlendAnalysis
{
    public string Blender { get; set; } = "";
    public string File { get; set; } = "";
    public List<BlendPart> Parts { get; set; } = new();
    public List<BlendImage> Images { get; set; } = new();
    /// <summary>Folder holding analysis.json, parts/ and images/.</summary>
    public string Folder { get; set; } = "";
}

/// <summary>A suggested model: parts that belong together, its textures, and whether it's a copy of another.</summary>
public sealed class BlendGroup
{
    public string Name { get; set; } = "";
    public List<string> Parts { get; set; } = new();
    /// <summary>Images that go with it. With two or more and <see cref="AsVariants"/>, they're alternatives.</summary>
    public List<string> Images { get; set; } = new();
    public bool AsVariants { get; set; }
    /// <summary>Images that are normal/specular/... maps rather than colour (found by name or by how they look).
    /// They go with every variant and are never alternatives themselves.</summary>
    public HashSet<string> Maps { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>What each map in <see cref="Maps"/> is (normal, specular...), by image name.</summary>
    public Dictionary<string, Preview.MapKind> MapKinds { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool IsColour(string image) => !Maps.Contains(image) && Preview.TextureGuess.LooksLikeColour(image);
    /// <summary>Name of the group this one is an exact copy of (same shape), or null.</summary>
    public string? DuplicateOf { get; set; }
    public bool Include { get; set; } = true;
    /// <summary>Colours on one texture sheet: one model, one texture offset per colour. Null when not an atlas.</summary>
    public List<Model.AtlasColour>? Colours { get; set; }
    /// <summary>Part each colour came from (same order as <see cref="Colours"/>), for "keep as separate models".</summary>
    public List<string>? ColourParts { get; set; }
    /// <summary>Offset of the square the exported part shows; the export moves its UVs back to the first square.</summary>
    public double[]? UvShift { get; set; }
    /// <summary>Copies of the colours (same mesh and square, e.g. lying instead of standing) left out.</summary>
    public int DroppedCopies { get; set; }
}

/// <summary>
/// Treats a .blend like a pack: Blender lists its parts and images, the app suggests groups (parts that sit
/// inside a bigger part, like wheels on a car or rocks on a tile, join it; identical copies are marked), you
/// check them, then Blender exports one FBX per group. The .blend is opened read-only and never saved.
/// </summary>
public static partial class BlendPack
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, PropertyNameCaseInsensitive = true };

    public static async Task<BlendAnalysis> AnalyseAsync(string blenderExe, string blendFile, string outDir, CancellationToken ct = default)
    {
        Directory.CreateDirectory(outDir);
        await RunAsync(blenderExe, blendFile, new[] { "analyse", outDir }, ct);
        var file = Path.Combine(outDir, "analysis.json");
        if (!System.IO.File.Exists(file)) throw new InvalidOperationException("Blender didn't write its analysis.");
        var a = Load(await System.IO.File.ReadAllTextAsync(file, ct));
        a.Folder = outDir;
        return a;
    }

    public static BlendAnalysis Load(string json) => JsonSerializer.Deserialize<BlendAnalysis>(json, Json) ?? new();

    /// <summary>Exports one FBX per included, non-duplicate group into <paramref name="outDir"/>. Returns file names by group.</summary>
    public static async Task<Dictionary<string, string>> ExportAsync(string blenderExe, string blendFile, IEnumerable<BlendGroup> groups, string outDir, CancellationToken ct = default)
    {
        var files = new Dictionary<string, string>();
        var plan = new List<object>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in groups.Where(g => g.Include && g.DuplicateOf == null && g.Parts.Count > 0))
        {
            var baseName = Organising.OrganisePlanner.Safe(g.Name);
            var f = baseName + ".fbx";
            for (int i = 2; !used.Add(f); i++) f = $"{baseName} ({i}).fbx";
            files[g.Name] = f;
            plan.Add(new { file = f, parts = g.Parts, uv_shift = g.Colours != null ? g.UvShift : null });
        }
        Directory.CreateDirectory(outDir);
        var planFile = Path.Combine(outDir, "..", "export-plan.json");
        await System.IO.File.WriteAllTextAsync(planFile, JsonSerializer.Serialize(new { groups = plan }), ct);
        await RunAsync(blenderExe, blendFile, new[] { "export", Path.GetFullPath(planFile), outDir }, ct);
        foreach (var (g, f) in files.ToList())
            if (!System.IO.File.Exists(Path.Combine(outDir, f))) files.Remove(g);
        return files;
    }

    private static async Task RunAsync(string blenderExe, string blendFile, string[] args, CancellationToken ct)
    {
        var script = Path.Combine(Path.GetTempPath(), "assetlibrarian_blend_pack.py");
        using (var res = typeof(BlendPack).Assembly.GetManifestResourceStream("blend_pack.py")!)
        using (var fs = System.IO.File.Create(script)) await res.CopyToAsync(fs, ct);
        var psi = new ProcessStartInfo(blenderExe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "--factory-startup", "-b", blendFile, "--python-exit-code", "1", "--python", script, "--" }.Concat(args)) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Couldn't start Blender.");
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        var stderr = p.StandardError.ReadToEndAsync(ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        try { await p.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw; }
        var output = await stdout + await stderr;
        if (p.ExitCode != 0 || !output.Contains("ASSETLIBRARIAN_DONE"))
        {
            var lines = output.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            var reason = lines.LastOrDefault(l => l.Contains("Error")) ?? string.Join(" | ", lines.TakeLast(2));
            throw new InvalidOperationException($"Blender couldn't read {Path.GetFileName(blendFile)}: {reason}");
        }
    }

    /// <summary>
    /// Suggested groups:
    /// 1. Collections, when the file uses two or more of them for models.
    /// 2. Otherwise each top-level part, with smaller parts that sit inside a bigger one joined to it
    ///    (wheels on a car, rocks on a flat tile). Parts of similar size side by side stay separate.
    /// 3. Parts with the same shape as an earlier one are marked as copies (keep one).
    /// 4. Generic names ("Plane.003", "Cube") become "&lt;file&gt;-1", "-2"... for you to rename.
    /// 5. Textures: the images the materials use; if none are linked, the file's unlinked images are offered as variants.
    /// </summary>
    public static List<BlendGroup> Suggest(BlendAnalysis a)
    {
        var parts = a.Parts.Where(p => p.BboxMin != null).ToList();
        var owner = parts.ToDictionary(p => p.Id, p => p.Id);
        var collections = parts.Select(p => p.Collection).Distinct().Count();
        List<List<BlendPart>> sets;
        if (collections >= 2 && parts.Count > collections)
            sets = parts.GroupBy(p => p.Collection ?? "").Select(g => g.ToList()).ToList();
        else
        {
            // Biggest first; each smaller part joins the smallest bigger part that contains it.
            var bySize = parts.OrderByDescending(p => p.Volume).ToList();
            foreach (var small in bySize)
            {
                BlendPart? host = null;
                foreach (var big in bySize)
                {
                    if (big == small || big.Volume <= small.Volume * 2.5 || owner[big.Id] != big.Id) continue;
                    if ((Containment(small, big) >= 0.5 || CentreInside(small, big)) && (host == null || big.Volume < host.Volume)) host = big;
                }
                if (host != null) owner[small.Id] = host.Id;
            }
            sets = parts.GroupBy(p => owner[p.Id]).Select(g => g.OrderByDescending(p => p.Volume).ToList()).ToList();
        }

        var stem = Path.GetFileNameWithoutExtension(a.File);
        var single = Regex.Replace(stem, @"(?<=[a-z])s$", "", RegexOptions.IgnoreCase); // "Scrolls" -> "Scroll"
        var linkedImages = a.Images.Where(i => i.Linked && i.File != null).Select(i => i.Name).ToList();
        var loose = a.Images.Where(i => !i.Linked && i.File != null).Select(i => i.Name).ToList();
        var groups = new List<BlendGroup>();
        var shapes = new Dictionary<string, string>();
        int n = 0;
        foreach (var set in sets.OrderBy(s => s[0].BboxMin![0]))
        {
            var main = set[0];
            var name = set.Count > 1 && collections >= 2 && main.Collection != null ? main.Collection : main.Name;
            if (GenericName().IsMatch(name)) name = $"{single}-{++n}";
            var imgs = set.SelectMany(p => p.Images).Distinct().ToList();
            if (imgs.Count == 0 && linkedImages.Count == 0) imgs = loose.ToList();
            var g = new BlendGroup { Name = name, Parts = set.Select(p => p.Id).ToList(), Images = imgs, AsVariants = imgs.Count(Preview.TextureGuess.LooksLikeColour) >= 2 && set.SelectMany(p => p.Images).Distinct().Count() < 2 };
            var key = string.Join("+", set.Select(p => p.Shape ?? p.Id));
            if (shapes.TryGetValue(key, out var first)) { g.DuplicateOf = first; g.Include = false; }
            else shapes[key] = g.Name;
            groups.Add(g);
        }
        FindAtlasColours(groups, a);
        return groups;
    }

    /// <summary>
    /// Single-part models with the same mesh whose UVs only point at different squares of one texture sheet are one
    /// model in several colours (Mini Library Books: 16 books on a 4x4 sheet). They become one group with a colour list.
    /// Only when the squares form an even grid; otherwise they stay separate models (each its own mesh).
    /// </summary>
    public static void FindAtlasColours(List<BlendGroup> groups, BlendAnalysis a)
    {
        var byId = a.Parts.ToDictionary(p => p.Id);
        var candidates = groups.Where(g => g.DuplicateOf == null && g.Parts.Count == 1 && byId.TryGetValue(g.Parts[0], out var p) && p.Geometry != null && p.UvBox is { Length: 4 })
            .GroupBy(g => byId[g.Parts[0]].Geometry!).Where(x => x.Count() >= 2);
        foreach (var set in candidates)
        {
            var members = set.Select(g => (Group: g, Box: byId[g.Parts[0]].UvBox!)).ToList();
            var grid = Grid(members.Select(m => m.Box).ToList());
            if (grid == null) continue;
            var (su, sv) = grid.Value;
            // Reading order of the sheet: top row first, left to right.
            var ordered = members.Select(m => (m.Group, Cu: Math.Floor(m.Box[0] / su + 1e-3), Cv: Math.Floor(m.Box[1] / sv + 1e-3)))
                .OrderByDescending(m => m.Cv).ThenBy(m => m.Cu).ToList();
            var keep = ordered[0].Group;
            // "book02" is just one of the colours: name the model after the file ("Mini_Library_Books" -> "Mini_Library_Book").
            var stem = Path.GetFileNameWithoutExtension(a.File);
            if (!string.IsNullOrWhiteSpace(stem) && set.Count() == groups.Count(x => x.DuplicateOf == null))
            {
                var old = keep.Name;
                keep.Name = Regex.Replace(stem, @"(?<=[a-z])s$", "", RegexOptions.IgnoreCase);
                foreach (var d in groups.Where(d => d.DuplicateOf == old)) d.DuplicateOf = keep.Name;
            }
            keep.Colours = ordered.Select((m, i) => new Model.AtlasColour { Name = $"Colour {i + 1}", U = Math.Round(m.Cu * su, 5), V = Math.Round(m.Cv * sv, 5) }).ToList();
            keep.ColourParts = ordered.Select(m => m.Group.Parts[0]).ToList();
            keep.UvShift = new[] { keep.Colours[0].U, keep.Colours[0].V };
            keep.AsVariants = false;
            foreach (var m in ordered.Skip(1))
            {
                groups.Remove(m.Group);
                foreach (var d in groups.Where(d => d.DuplicateOf == m.Group.Name)) d.DuplicateOf = keep.Name; // turned copies of any colour are copies of the model
            }
            // Copies of the colours (the same book lying instead of standing) are dropped: one card, not 16 greyed-out ones.
            var copies = groups.Where(d => d.DuplicateOf != null && (d.DuplicateOf == keep.Name || ordered.Any(m => m.Group.Name == d.DuplicateOf))).ToList();
            keep.DroppedCopies = copies.Count;
            foreach (var d in copies) groups.Remove(d);
        }
    }

    /// <summary>The square size when every UV box sits inside one square of an even grid (1/size is a whole number)
    /// at the same place within its square. Null otherwise.</summary>
    internal static (double U, double V)? Grid(List<double[]> boxes)
    {
        const double tol = 0.004;
        double Step(int lo, int hi)
        {
            var mins = boxes.Select(b => b[lo]).OrderBy(x => x).ToList();
            var diffs = mins.Zip(mins.Skip(1), (x, y) => y - x).Where(d => d > tol).ToList();
            double size = boxes.Max(b => b[hi] - b[lo]);
            if (diffs.Count == 0) return 1;
            double step = diffs.Min();
            // Snap to 1/n so the sheet divides evenly.
            double n = Math.Round(1 / step);
            return n >= 1 && Math.Abs(1 / n - step) <= tol && size <= 1 / n + tol ? 1 / n : double.NaN;
        }
        double su = Step(0, 2), sv = Step(1, 3);
        if (double.IsNaN(su) || double.IsNaN(sv) || (su == 1 && sv == 1)) return null;
        double? inU = null, inV = null;
        foreach (var b in boxes)
        {
            double cu = Math.Floor(b[0] / su + 1e-3) * su, cv = Math.Floor(b[1] / sv + 1e-3) * sv;
            if (b[2] - cu > su + tol || b[3] - cv > sv + tol) return null; // spills into the next square
            inU ??= b[0] - cu; inV ??= b[1] - cv;
            if (Math.Abs(b[0] - cu - inU.Value) > tol || Math.Abs(b[1] - cv - inV.Value) > tol) return null;
        }
        return (su, sv);
    }

    /// <summary>
    /// Packs the exported FBX files and the chosen images into a store-only zip (Models/, Textures/) so the normal
    /// import review can take over (licence, tags, place). Returns the review, set up with the groups and the .blend as original.
    /// </summary>
    public static Import.PackReview BuildReview(string blendFile, BlendAnalysis a, IReadOnlyList<BlendGroup> groups, Dictionary<string, string> exported, string exportDir, string zipPath)
    {
        var imagesByName = a.Images.Where(i => i.File != null).ToDictionary(i => i.Name, i => i.File!);
        var planned = new List<Import.PlannedGroup>();
        using (var zip = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
        {
            var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Add(string src, string inner)
            {
                if (added.Add(inner)) System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(zip, src, inner, System.IO.Compression.CompressionLevel.NoCompression);
            }
            foreach (var g in groups)
            {
                if (!exported.TryGetValue(g.Name, out var fbx)) continue;
                var main = "Models/" + fbx;
                Add(Path.Combine(exportDir, fbx), main);
                var pg = new Import.PlannedGroup { Name = g.Name, Main = main, Colours = g.Colours };
                foreach (var img in g.Images)
                {
                    if (!imagesByName.TryGetValue(img, out var file)) continue;
                    var inner = "Textures/" + file;
                    Add(Path.Combine(a.Folder, "images", file), inner);
                    // Only colour textures are alternatives; normal/specular/... maps go with every variant.
                    if (g.AsVariants && g.Images.Count(g.IsColour) > 1 && g.IsColour(img) && Preview.TextureGuess.LooksLikeColour(file))
                        pg.Variants.Add((Path.GetFileNameWithoutExtension(file), new List<string> { inner }));
                    else pg.Related.Add(inner);
                    if (g.MapKinds.TryGetValue(img, out var kind) && kind != Preview.MapKind.Colour) (pg.MapKinds ??= new())[inner] = kind.ToString();
                }
                planned.Add(pg);
            }
        }
        var r = Import.PackImporter.Analyse(zipPath);
        r.OriginalPath = blendFile;
        r.KeepArchive = true; // the .blend is kept as the pack's source file unless you untick it
        r.SourceBytes = new FileInfo(blendFile).Length;
        r.Name = Path.GetFileNameWithoutExtension(blendFile);
        r.Domain = "3D";
        r.Groups.AddRange(planned);
        return r;
    }

    [GeneratedRegex(@"^(plane|cube|cylinder|sphere|uv ?sphere|ico ?sphere|cone|torus|circle|object|mesh|empty|geo|grid|untitled)(\.\d+|_\d+| \d+)?$", RegexOptions.IgnoreCase)]
    private static partial Regex GenericName();

    /// <summary>The middle of <paramref name="small"/> is inside <paramref name="big"/>'s box grown by 15% (wheels poke out below a car body).
    /// For flat parts the height may go up to the tile's width (things standing on it).</summary>
    internal static bool CentreInside(BlendPart small, BlendPart big)
    {
        double[] sMin = small.BboxMin!, sMax = small.BboxMax!, bMin = big.BboxMin!, bMax = big.BboxMax!;
        double bx = bMax[0] - bMin[0], by = bMax[1] - bMin[1], bz = bMax[2] - bMin[2];
        bool flat = bz < 0.1 * Math.Max(bx, by);
        for (int i = 0; i < 3; i++)
        {
            double c = (sMin[i] + sMax[i]) / 2, size = bMax[i] - bMin[i];
            double lo = bMin[i] - 0.15 * size, hi = bMax[i] + (flat && i == 2 ? Math.Max(bx, by) : 0.15 * size);
            if (c < lo || c > hi) return false;
        }
        return true;
    }

    /// <summary>How much of <paramref name="small"/> lies inside <paramref name="big"/>'s box (0..1).
    /// For flat parts (tiles, floors) only the ground plan counts, so things standing on them still belong.</summary>
    internal static double Containment(BlendPart small, BlendPart big)
    {
        double[] sMin = small.BboxMin!, sMax = small.BboxMax!, bMin = big.BboxMin!, bMax = big.BboxMax!;
        double bx = bMax[0] - bMin[0], by = bMax[1] - bMin[1], bz = bMax[2] - bMin[2];
        bool flat = bz < 0.1 * Math.Max(bx, by);
        double total = 1, inside = 1;
        for (int i = 0; i < (flat ? 2 : 3); i++)
        {
            double len = Math.Max(1e-6, sMax[i] - sMin[i]);
            double overlap = Math.Max(0, Math.Min(sMax[i], bMax[i]) - Math.Max(sMin[i], bMin[i]));
            total *= len; inside *= Math.Min(len, overlap);
        }
        if (flat && (sMin[2] > bMax[2] + Math.Max(bx, by) || sMax[2] < bMin[2] - 0.05 * Math.Max(bx, by))) return 0; // far above or below
        return inside / total;
    }
}
