using System.Text.RegularExpressions;

namespace AssetLibrarian.Core.Preview;

/// <summary>
/// The objects inside one model file (an FBX with several meshes, a .blend exported for preview...), so a preview can
/// show one of them on its own. A part is every mesh under one named object: a mesh with two materials is still one part.
/// </summary>
public static class PreviewParts
{
    /// <summary>The picker's first entry: everything in the file.</summary>
    public const string Whole = "Whole model";

    // Assimp adds helper nodes for FBX pivots ("Cube_$AssimpFbx$_Translation"); the object's own name is before them.
    private static readonly Regex AssimpSuffix = new(@"_\$AssimpFbx\$_\w+$", RegexOptions.Compiled);
    private static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase) { "", "RootNode", "Root", "Scene", "defaultobject", "default" };

    /// <summary>The name of the object a mesh belongs to: its node's name, else the mesh's own name.</summary>
    public static string NameOf(PreviewMesh mesh, int index)
    {
        var node = AssimpSuffix.Replace(mesh.NodeName ?? "", "").Trim();
        if (!Generic.Contains(node)) return node;
        var own = (mesh.MeshName ?? "").Trim();
        return Generic.Contains(own) ? $"Part {index + 1}" : own;
    }

    /// <summary>Each object's name once, in file order. Fewer than two means there is nothing to pick between.</summary>
    public static List<string> Names(PreviewModel model)
    {
        var names = new List<string>();
        for (int i = 0; i < model.Meshes.Count; i++)
        {
            var n = NameOf(model.Meshes[i], i);
            if (!names.Contains(n, StringComparer.OrdinalIgnoreCase)) names.Add(n);
        }
        return names;
    }

    /// <summary>
    /// The model with only the meshes of one object (the same mesh objects, so textures set on them carry over).
    /// <see cref="Whole"/>, null or an unknown name give the model itself.
    /// </summary>
    public static PreviewModel Only(PreviewModel model, string? part)
    {
        if (part == null || part == Whole) return model;
        var picked = new PreviewModel { Animations = model.Animations, Bones = model.Bones, Materials = model.Materials };
        for (int i = 0; i < model.Meshes.Count; i++)
            if (NameOf(model.Meshes[i], i).Equals(part, StringComparison.OrdinalIgnoreCase)) picked.Meshes.Add(model.Meshes[i]);
        if (picked.Meshes.Count == 0) return model;
        picked.TextureNames.AddRange(model.TextureNames);
        return picked;
    }
}
