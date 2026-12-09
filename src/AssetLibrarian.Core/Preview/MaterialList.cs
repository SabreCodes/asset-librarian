using System.Text.RegularExpressions;

namespace AssetLibrarian.Core.Preview;

/// <summary>
/// Synty's "MaterialList_&lt;Pack&gt;.txt": for every prefab and mesh, the material slot and the textures it uses, e.g.
/// <code>
/// Prefab Name: SM_Prop_Reindeer_01
///     Mesh Name: SM_Prop_Reindeer_01
///         Slot: Polygon_Holidays_2025_01
///             Albedo: PolygonHolidays_2025_01.png (_BaseMap)
/// </code>
/// It says which colour texture a model really uses, which beats the name stored in the FBX (that can be an
/// effect map, e.g. a scrolling emission strip).
/// </summary>
public static class MaterialList
{
    public static bool IsMaterialList(string fileName) =>
        Regex.IsMatch(Path.GetFileName(fileName), @"^MaterialList.*\.txt$", RegexOptions.IgnoreCase);

    /// <summary>Prefab or mesh name → its colour (albedo) texture file names, in order. The first is the main one.</summary>
    public static Dictionary<string, List<string>> Parse(string text)
    {
        var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        string? prefab = null, mesh = null;
        void Add(string? key, string tex)
        {
            if (key == null) return;
            if (!map.TryGetValue(key, out var l)) map[key] = l = new();
            if (!l.Contains(tex, StringComparer.OrdinalIgnoreCase)) l.Add(tex);
        }
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("Prefab Name:", StringComparison.OrdinalIgnoreCase)) { prefab = line[12..].Trim(); mesh = null; continue; }
            if (line.StartsWith("Mesh Name:", StringComparison.OrdinalIgnoreCase)) { mesh = line[10..].Trim(); continue; }
            var m = Regex.Match(line, @"^(?:Albedo|Base\s*Map|Base\s*Color|Diffuse|Main\s*Tex)\s*:\s*(.+?\.(?:png|tga|psd|jpe?g|tif{1,2}|exr|dds))\b", RegexOptions.IgnoreCase);
            if (!m.Success) continue;
            Add(mesh, m.Groups[1].Value);
            Add(prefab, m.Groups[1].Value);
        }
        return map;
    }

    /// <summary>
    /// The colour texture for one mesh of a model file: by the mesh's own names first (a prefab can have meshes with
    /// different textures), then by the model file's name. Null when the list names neither.
    /// </summary>
    public static string? TextureFor(IReadOnlyDictionary<string, List<string>> map, string modelPath, params string?[] meshNames)
    {
        foreach (var n in meshNames)
            if (!string.IsNullOrWhiteSpace(n) && map.TryGetValue(n.Trim(), out var ml) && ml.Count > 0) return ml[0];
        var stem = Path.GetFileNameWithoutExtension(modelPath);
        return map.TryGetValue(stem, out var l) && l.Count > 0 ? l[0] : null;
    }

    /// <summary>True when the list names this model file or any of the given mesh names.</summary>
    public static bool Covers(IReadOnlyDictionary<string, List<string>> map, string modelPath, IEnumerable<string?> meshNames) =>
        map.ContainsKey(Path.GetFileNameWithoutExtension(modelPath)) || meshNames.Any(n => !string.IsNullOrWhiteSpace(n) && map.ContainsKey(n.Trim()));
}
