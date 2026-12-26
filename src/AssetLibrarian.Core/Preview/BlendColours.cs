using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using AssetLibrarian.Core.Scanning;

namespace AssetLibrarian.Core.Preview;

/// <summary>
/// Finds the .blend that holds a grey model's colours. Older Blender versions saved .fbx and .obj files as plain grey when
/// the colour was set on a material node, so a pack can have its colours only in the .blend files that come with it.
/// </summary>
public static class BlendColours
{
    /// <summary>True when nothing in the model has a colour or texture of its own.</summary>
    public static bool IsPlainGrey(PreviewModel m) => m.Meshes.Count > 0 && m.Meshes.All(x => x.Texture == null && !x.HasOwnColour);

    /// <summary>The loose .blend with the model's name in the same pack, or null.</summary>
    public static AssetRecord? BlendFor(AssetRecord model, IEnumerable<AssetRecord> assets)
    {
        if (model.IsInContainer || model.PackKey.Length == 0) return null;
        var name = Path.GetFileNameWithoutExtension(model.Name) + ".blend";
        return assets.Where(b => !b.IsInContainer && b.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
                                 && b.PackKey.Equals(model.PackKey, StringComparison.OrdinalIgnoreCase) && !PackDetector.InQuarantine(b.Path))
            .OrderBy(b => b.Path.Length).ThenBy(b => b.Path, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
    }
}
