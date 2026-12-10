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

    /// <summary>
    /// Each object's name once, sorted the way people count (Plank.2 before Plank.10). Fewer than two means there is
    /// nothing to pick between.
    /// </summary>
    public static List<string> Names(PreviewModel model)
    {
        var names = new List<string>();
        for (int i = 0; i < model.Meshes.Count; i++)
        {
            var n = NameOf(model.Meshes[i], i);
            if (!names.Contains(n, StringComparer.OrdinalIgnoreCase)) names.Add(n);
        }
        names.Sort(NaturalOrder.Instance);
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

/// <summary>Compares names with their numbers as numbers: "Plank.2" &lt; "Plank.10", "Part 9" &lt; "Part 10". Letter case is ignored.</summary>
public sealed class NaturalOrder : IComparer<string>
{
    public static readonly NaturalOrder Instance = new();

    public int Compare(string? a, string? b)
    {
        if (ReferenceEquals(a, b)) return 0;
        if (a == null) return -1;
        if (b == null) return 1;
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
            {
                int si = i, sj = j;
                while (i < a.Length && char.IsDigit(a[i])) i++;
                while (j < b.Length && char.IsDigit(b[j])) j++;
                // Spans, not substrings: sorting a big library compares names hundreds of thousands of times.
                var na = a.AsSpan(si, i - si).TrimStart('0'); var nb = b.AsSpan(sj, j - sj).TrimStart('0');
                if (na.Length != nb.Length) return na.Length.CompareTo(nb.Length);
                int c = na.SequenceCompareTo(nb);
                if (c != 0) return c;
                if (i - si != j - sj) return (i - si).CompareTo(j - sj); // "01" after "1"
            }
            else
            {
                int c = char.ToUpperInvariant(a[i]).CompareTo(char.ToUpperInvariant(b[j]));
                if (c != 0) return c;
                i++; j++;
            }
        }
        int rest = (a.Length - i).CompareTo(b.Length - j);
        return rest != 0 ? rest : string.CompareOrdinal(a, b);
    }
}
