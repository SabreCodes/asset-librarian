using AssetLibrarian.Core.Model;

namespace AssetLibrarian.Core.Organising;

/// <summary>
/// Works out the "base assets" of a library: each model or prefab with the textures and materials it needs.
/// Saved groups (from an import review or edited by hand) are kept as they are; the rest are worked out on the fly.
/// </summary>
public sealed class GroupIndex
{
    private readonly Dictionary<string, AssetGroup> _byMain = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _hidden = new(StringComparer.OrdinalIgnoreCase);

    public GroupIndex(Catalogue cat, RelationFinder relations)
    {
        var ids = cat.Assets.Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // A saved group whose model is gone (deleted or moved outside the app) must not keep hiding its textures.
        foreach (var g in cat.Groups) if (ids.Contains(g.MainId)) _byMain.TryAdd(g.MainId, g);
        // A saved group with no files of its own yet (e.g. variations linked during an import) gets the textures and
        // materials its models need, found the usual way.
        var byId = cat.Assets.GroupBy(a => a.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(x => x.Key, x => x.First(), StringComparer.OrdinalIgnoreCase);
        foreach (var g in _byMain.Values.Where(g => g.RelatedIds.Count == 0))
            foreach (var id in (g.Shapes ?? new()).Select(s => s.AssetId).Prepend(g.MainId))
                if (byId.TryGetValue(id, out var m))
                    foreach (var r in SupportFiles(m, relations)) if (!g.RelatedIds.Contains(r, StringComparer.OrdinalIgnoreCase)) g.RelatedIds.Add(r);
        foreach (var a in cat.Assets)
        {
            if (_byMain.ContainsKey(a.Id) || !IsBase(a)) continue;
            var related = SupportFiles(a, relations);
            if (related.Count == 0) continue;
            _byMain[a.Id] = new AssetGroup { Name = System.IO.Path.GetFileNameWithoutExtension(a.Name), MainId = a.Id, RelatedIds = related };
        }
        // Other shapes of an asset (the open book of a closed one) show under it, not as their own entry.
        foreach (var sh in _byMain.Values.SelectMany(g => g.Shapes ?? new()).Select(x => x.AssetId).ToList())
            if (ids.Contains(sh)) { _hidden.Add(sh); if (_byMain.TryGetValue(sh, out var own) && !own.Confirmed) _byMain.Remove(sh); }
        foreach (var g in _byMain.Values)
            foreach (var r in g.RelatedIds.Concat(g.Variants?.SelectMany(v => v.TextureIds) ?? Enumerable.Empty<string>()))
                if (ids.Contains(r) && !_byMain.ContainsKey(r)) _hidden.Add(r);
    }

    /// <summary>
    /// Textures, materials and shaders a model needs, following materials to their textures
    /// (an OBJ names its .mtl, the .mtl names the PNG).
    /// </summary>
    private static List<string> SupportFiles(AssetRecord a, RelationFinder relations)
    {
        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { a.Id };
        var queue = new Queue<(AssetRecord R, int Depth)>();
        queue.Enqueue((a, 0));
        while (queue.Count > 0)
        {
            var (cur, depth) = queue.Dequeue();
            foreach (var r in relations.Find(cur).Required)
            {
                if (r.Kind is not (AssetKind.Texture or AssetKind.Material or AssetKind.Shader) || !seen.Add(r.Id)) continue;
                found.Add(r.Id);
                if (r.Kind != AssetKind.Texture && depth < 3) queue.Enqueue((r, depth + 1));
            }
        }
        return found;
    }

    /// <summary>Models, prefabs and scenes are what you pick; their textures and materials come along.</summary>
    public static bool IsBase(AssetRecord a) => a.Kind is AssetKind.Model or AssetKind.Prefab or AssetKind.Scene;

    public AssetGroup? GroupFor(string assetId) => _byMain.GetValueOrDefault(assetId);
    public IEnumerable<AssetGroup> All => _byMain.Values;

    /// <summary>True for a texture/material that belongs to some base asset, so the main list can leave it out.</summary>
    public bool IsRelatedOnly(string assetId) => _hidden.Contains(assetId);

    public int HiddenCount => _hidden.Count;
}

/// <summary>Hand edits to groups.</summary>
public static class GroupEdit
{
    /// <summary>
    /// Makes <paramref name="others"/> extra shapes of <paramref name="main"/> (an open book of a closed one): one entry in
    /// the library, both meshes go to projects, they share textures and colours. Their own groups merge into main's.
    /// Returns main's group (saved in the catalogue).
    /// </summary>
    public static AssetGroup JoinShapes(Catalogue cat, GroupIndex? groups, AssetRecord main, IReadOnlyList<AssetRecord> others)
    {
        var g = cat.Groups.FirstOrDefault(x => x.MainId.Equals(main.Id, StringComparison.OrdinalIgnoreCase));
        if (g == null)
        {
            var auto = groups?.GroupFor(main.Id);
            g = new AssetGroup { Name = auto?.Name ?? Path.GetFileNameWithoutExtension(main.Name), MainId = main.Id, RelatedIds = auto?.RelatedIds.ToList() ?? new() };
            cat.Groups.Add(g);
        }
        g.Confirmed = true;
        g.Shapes ??= new();
        foreach (var o in others)
        {
            if (o.Id.Equals(main.Id, StringComparison.OrdinalIgnoreCase) || g.Shapes.Any(s => s.AssetId.Equals(o.Id, StringComparison.OrdinalIgnoreCase))) continue;
            var og = cat.Groups.FirstOrDefault(x => x.MainId.Equals(o.Id, StringComparison.OrdinalIgnoreCase)) ?? groups?.GroupFor(o.Id);
            var name = ShapeName(main.Name, o.Name);
            g.Shapes.Add(new ShapeVariant { Name = name, AssetId = o.Id });
            if (og != null)
            {
                foreach (var r in og.RelatedIds) if (!g.RelatedIds.Contains(r, StringComparer.OrdinalIgnoreCase)) g.RelatedIds.Add(r);
                if (g.Colours == null && og.Colours != null) g.Colours = og.Colours;
                if (g.Variants == null && og.Variants != null) g.Variants = og.Variants;
                foreach (var s in og.Shapes ?? new()) if (!g.Shapes.Any(x => x.AssetId == s.AssetId)) g.Shapes.Add(s);
                cat.Groups.Remove(og);
            }
        }
        return g;
    }

    /// <summary>What makes the other file different: "Mini_Library_Books_Open" next to "Mini_Library_Books" is "Open".</summary>
    public static string ShapeName(string mainFile, string otherFile)
    {
        static string Single(string w) => w.Length > 3 && w.EndsWith('s') ? w[..^1] : w;
        static string[] Words(string f) => System.Text.RegularExpressions.Regex.Split(Path.GetFileNameWithoutExtension(f), @"[\s_\-.()]+").Where(w => w.Length > 0).ToArray();
        var have = Words(mainFile).Select(w => Single(w.ToLowerInvariant())).ToHashSet();
        var extra = Words(otherFile).Where(w => !have.Contains(Single(w.ToLowerInvariant()))).ToList();
        var name = string.Join(" ", extra);
        return name.Length is > 0 and <= 30 ? name : Path.GetFileNameWithoutExtension(otherFile);
    }

    /// <summary>Separates a shape from its asset again (it gets its own entry back).</summary>
    public static void RemoveShape(Catalogue cat, AssetGroup g, string assetId) => g.Shapes?.RemoveAll(s => s.AssetId.Equals(assetId, StringComparison.OrdinalIgnoreCase));
}
