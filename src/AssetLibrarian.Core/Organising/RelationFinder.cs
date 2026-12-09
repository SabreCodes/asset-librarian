using System.Text.RegularExpressions;
using AssetLibrarian.Core.Model;

namespace AssetLibrarian.Core.Organising;

public sealed class RelatedSet
{
    /// <summary>Things the selected asset needs to look right (textures, materials, meshes it references).</summary>
    public List<AssetRecord> Required { get; } = new();
    /// <summary>Probably wanted too (animations for a character, prefabs that use a mesh, material lists).</summary>
    public List<AssetRecord> Suggested { get; } = new();
    public List<string> Notes { get; } = new();
}

/// <summary>
/// "Select a model and it selects its textures and animations." For .unitypackage contents this follows Unity's own
/// GUID references exactly. For loose files it uses the texture names stored in the FBX, then naming conventions.
/// </summary>
public sealed partial class RelationFinder
{
    private readonly Catalogue _cat;
    private readonly Dictionary<string, Dictionary<string, AssetRecord>> _byPackageGuid = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<AssetRecord>> _referrers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<AssetRecord>> _byPack = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<AssetRecord>> _byName = new(StringComparer.OrdinalIgnoreCase);

    public RelationFinder(Catalogue cat)
    {
        _cat = cat;
        foreach (var a in cat.Assets)
        {
            (_byPack.TryGetValue(a.PackKey, out var l) ? l : _byPack[a.PackKey] = new()).Add(a);
            (_byName.TryGetValue(a.Name, out var n) ? n : _byName[a.Name] = new()).Add(a);
            if (a.UnityGuid == null) continue;
            (_byPackageGuid.TryGetValue(a.Path, out var d) ? d : _byPackageGuid[a.Path] = new(StringComparer.OrdinalIgnoreCase))[a.UnityGuid] = a;
            if (a.DependsOnGuids != null)
                foreach (var g in a.DependsOnGuids)
                {
                    var key = a.Path + "|" + g;
                    (_referrers.TryGetValue(key, out var r) ? r : _referrers[key] = new()).Add(a);
                }
        }
    }

    public RelatedSet Find(AssetRecord asset) => asset.UnityGuid != null ? FindInPackage(asset) : FindLoose(asset);

    /// <summary>Everything needed for a set of assets (used by export), without duplicates.</summary>
    public List<AssetRecord> Closure(IEnumerable<AssetRecord> selection, bool includeSuggested)
    {
        var result = new Dictionary<string, AssetRecord>();
        foreach (var a in selection)
        {
            result.TryAdd(a.Id, a);
            var rel = Find(a);
            foreach (var r in rel.Required) result.TryAdd(r.Id, r);
            if (includeSuggested) foreach (var r in rel.Suggested) result.TryAdd(r.Id, r);
        }
        return result.Values.ToList();
    }

    private RelatedSet FindInPackage(AssetRecord asset)
    {
        var set = new RelatedSet();
        var guids = _byPackageGuid[asset.Path];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { asset.UnityGuid! };

        void Walk(AssetRecord a, List<AssetRecord> into)
        {
            if (a.DependsOnGuids == null) return;
            foreach (var g in a.DependsOnGuids)
            {
                if (!seen.Add(g) || !guids.TryGetValue(g, out var dep)) continue; // built-in Unity GUIDs aren't in the package
                into.Add(dep);
                Walk(dep, into);
            }
        }
        Walk(asset, set.Required);

        // For a mesh or texture, the prefabs/materials that use it are what you'd actually drop into a scene.
        if (asset.Kind is AssetKind.Model or AssetKind.Texture or AssetKind.Animation)
        {
            if (_referrers.TryGetValue(asset.Path + "|" + asset.UnityGuid, out var users))
            {
                foreach (var u in users.Where(u => u.Kind is AssetKind.Prefab or AssetKind.Material or AssetKind.AnimatorController).Take(50))
                {
                    if (!seen.Add(u.UnityGuid!)) continue;
                    set.Suggested.Add(u);
                    Walk(u, set.Suggested);
                }
            }
        }
        set.Notes.Add("Followed Unity's GUID references inside the package.");
        return set;
    }

    private RelatedSet FindLoose(AssetRecord asset)
    {
        var set = new RelatedSet();
        var packAssets = _byPack.GetValueOrDefault(asset.PackKey) ?? new();
        var stem = Stem(asset.Name);

        if (asset.Kind is AssetKind.Model or AssetKind.Animation)
        {
            // 1. Texture names written inside the FBX/OBJ.
            if (asset.ReferencedFiles != null)
            {
                foreach (var refName in asset.ReferencedFiles)
                {
                    var match = packAssets.FirstOrDefault(p => Same(asset, p) && p.Kind == AssetKind.Texture && p.Name.Equals(refName, StringComparison.OrdinalIgnoreCase))
                                ?? packAssets.Where(p => Same(asset, p) && p.Kind == AssetKind.Texture && EndsWithName(refName, p.Name)).MaxBy(p => p.Name.Length)
                                ?? _byName.GetValueOrDefault(refName)?.FirstOrDefault(p => !p.IsInContainer);
                    if (match != null && !set.Required.Contains(match)) set.Required.Add(match);
                }
                if (set.Required.Count > 0) set.Notes.Add("Textures found from names stored inside the model file.");
            }

            // 2. Naming conventions: Model_Albedo.png, Model_Normal.png, Model.mtl, Model.mat
            foreach (var p in packAssets.Where(p => Same(asset, p) && p != asset))
            {
                if (p.Kind is AssetKind.Texture or AssetKind.Material && Stem(p.Name).StartsWith(stem, StringComparison.OrdinalIgnoreCase) && !set.Required.Contains(p))
                    set.Required.Add(p);
            }

            // 3. Small packs with a shared texture atlas (Synty-style): if nothing matched, offer the pack's textures.
            if (set.Required.Count == 0)
            {
                var textures = packAssets.Where(p => Same(asset, p) && p.Kind == AssetKind.Texture).ToList();
                if (textures.Count is > 0 and <= 6)
                {
                    set.Required.AddRange(textures);
                    set.Notes.Add("No texture named in the model, so the pack's shared texture(s) were picked.");
                }
                else if (textures.Count > 6)
                    set.Notes.Add($"No texture named in the model and the pack has {textures.Count}; pick manually.");
            }

            // Animations: Unity's Model@Clip convention, then clips in the same pack's animation folders.
            if (asset.Kind == AssetKind.Model)
            {
                foreach (var p in packAssets.Where(p => Same(asset, p) && p.Kind == AssetKind.Animation))
                {
                    if (p.Name.StartsWith(stem + "@", StringComparison.OrdinalIgnoreCase)) set.Required.Add(p);
                    else set.Suggested.Add(p);
                }
                if (set.Suggested.Count > 40)
                {
                    set.Notes.Add($"{set.Suggested.Count} other animations in this pack; only the first 40 are suggested.");
                    set.Suggested.RemoveRange(40, set.Suggested.Count - 40);
                }
            }

            // Material lists Synty ships as text files.
            foreach (var p in packAssets.Where(p => Same(asset, p) && p.Kind == AssetKind.Document && p.Name.Contains("Material", StringComparison.OrdinalIgnoreCase)))
                set.Suggested.Add(p);
        }
        else if (asset.Kind == AssetKind.Material && asset.ReferencedFiles != null)
        {
            // A loose material file (.mtl) names its texture maps ("map_Kd Potion_Red.png": the name is the last word).
            foreach (var raw in asset.ReferencedFiles)
            {
                var refName = raw.StartsWith("map_", StringComparison.OrdinalIgnoreCase) || raw.StartsWith("bump ", StringComparison.OrdinalIgnoreCase) || raw.StartsWith("norm ", StringComparison.OrdinalIgnoreCase)
                    ? raw[(raw.IndexOf(' ') + 1)..].Trim() : raw;
                var match = packAssets.FirstOrDefault(p => Same(asset, p) && p.Kind == AssetKind.Texture && p.Name.Equals(refName, StringComparison.OrdinalIgnoreCase))
                            ?? packAssets.Where(p => Same(asset, p) && p.Kind == AssetKind.Texture && EndsWithName(refName, p.Name)).MaxBy(p => p.Name.Length)
                            ?? _byName.GetValueOrDefault(refName)?.FirstOrDefault(p => !p.IsInContainer);
                if (match != null && !set.Required.Contains(match)) set.Required.Add(match);
            }
        }
        else if (asset.Kind == AssetKind.Texture)
        {
            // Other maps of the same material: X_Albedo with X_Normal, X_Metallic...
            var baseName = MapSuffix().Replace(stem, "");
            foreach (var p in packAssets.Where(p => p != asset && Same(asset, p) && p.Kind == AssetKind.Texture
                                                    && MapSuffix().Replace(Stem(p.Name), "").Equals(baseName, StringComparison.OrdinalIgnoreCase)))
                set.Required.Add(p);
            foreach (var m in packAssets.Where(p => p.Kind == AssetKind.Model && p.ReferencedFiles?.Any(r => EndsWithName(r, asset.Name)) == true))
                set.Suggested.Add(m);
        }
        else if (asset.Kind == AssetKind.Audio)
        {
            // Numbered variations: Footstep_Grass_01.wav, _02, _03...
            var baseName = TrailingNumber().Replace(stem, "");
            if (baseName.Length > 2 && baseName != stem)
                foreach (var p in packAssets.Where(p => p != asset && p.Kind == AssetKind.Audio && TrailingNumber().Replace(Stem(p.Name), "").Equals(baseName, StringComparison.OrdinalIgnoreCase)))
                    set.Suggested.Add(p);
        }
        return set;
    }

    /// <summary>Loose files relate to loose files; entries in a zip relate to entries in the same zip.</summary>
    private static bool Same(AssetRecord asset, AssetRecord p) => asset.IsInContainer ? p.Path == asset.Path && p.IsInContainer : !p.IsInContainer;

    private static string Stem(string name) => System.IO.Path.GetFileNameWithoutExtension(name);

    /// <summary>True if a referenced name (which may carry junk bytes from the FBX in front) ends with the file name.</summary>
    private static bool EndsWithName(string reference, string fileName) =>
        reference.EndsWith(fileName, StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"[_\- ](albedo|basecolou?r|base_colou?r|diffuse|diff|col|color|colour|normal|nrm|norm|n|metallic|metal|met|roughness|rough|ao|occlusion|height|disp|displacement|emission|emissive|emit|mask|smoothness|spec|specular|d|m|r)$", RegexOptions.IgnoreCase)]
    private static partial Regex MapSuffix();

    [GeneratedRegex(@"[_\- ]?\d+$")]
    private static partial Regex TrailingNumber();
}
