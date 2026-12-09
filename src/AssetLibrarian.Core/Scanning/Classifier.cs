using AssetLibrarian.Core.Model;

namespace AssetLibrarian.Core.Scanning;

/// <summary>Decides an asset's kind from its extension and path, and which folder it belongs in.</summary>
public static class Classifier
{
    private static readonly Dictionary<string, AssetKind> ByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        // 3D
        [".fbx"] = AssetKind.Model, [".obj"] = AssetKind.Model, [".dae"] = AssetKind.Model, [".gltf"] = AssetKind.Model,
        [".glb"] = AssetKind.Model, [".3ds"] = AssetKind.Model, [".stl"] = AssetKind.Model, [".ply"] = AssetKind.Model,
        [".mtl"] = AssetKind.Material, [".mat"] = AssetKind.Material,
        [".anim"] = AssetKind.Animation, [".controller"] = AssetKind.AnimatorController, [".overrideController"] = AssetKind.AnimatorController,
        [".prefab"] = AssetKind.Prefab, [".unity"] = AssetKind.Scene,
        [".shader"] = AssetKind.Shader, [".shadergraph"] = AssetKind.Shader, [".shadersubgraph"] = AssetKind.Shader,
        [".hlsl"] = AssetKind.Shader, [".cginc"] = AssetKind.Shader, [".compute"] = AssetKind.Shader,
        // 2D
        [".png"] = AssetKind.Texture, [".jpg"] = AssetKind.Texture, [".jpeg"] = AssetKind.Texture, [".tga"] = AssetKind.Texture,
        [".tif"] = AssetKind.Texture, [".tiff"] = AssetKind.Texture, [".bmp"] = AssetKind.Texture, [".gif"] = AssetKind.Texture,
        [".dds"] = AssetKind.Texture, [".exr"] = AssetKind.Texture, [".hdr"] = AssetKind.Texture, [".webp"] = AssetKind.Texture,
        [".psd"] = AssetKind.SourceArt, [".blend"] = AssetKind.SourceArt, [".max"] = AssetKind.SourceArt, [".ma"] = AssetKind.SourceArt,
        [".mb"] = AssetKind.SourceArt, [".spp"] = AssetKind.SourceArt, [".sbsar"] = AssetKind.SourceArt, [".kra"] = AssetKind.SourceArt,
        [".xcf"] = AssetKind.SourceArt, [".ai"] = AssetKind.SourceArt, [".ztl"] = AssetKind.SourceArt,
        // Audio / video
        [".wav"] = AssetKind.Audio, [".mp3"] = AssetKind.Audio, [".ogg"] = AssetKind.Audio, [".flac"] = AssetKind.Audio,
        [".aif"] = AssetKind.Audio, [".aiff"] = AssetKind.Audio, [".m4a"] = AssetKind.Audio,
        [".mp4"] = AssetKind.Video, [".mov"] = AssetKind.Video, [".webm"] = AssetKind.Video, [".avi"] = AssetKind.Video,
        // Other
        [".ttf"] = AssetKind.Font, [".otf"] = AssetKind.Font,
        [".cs"] = AssetKind.Script, [".js"] = AssetKind.Script,
        [".txt"] = AssetKind.Document, [".md"] = AssetKind.Document, [".pdf"] = AssetKind.Document, [".rtf"] = AssetKind.Document,
        [".html"] = AssetKind.Document, [".htm"] = AssetKind.Document, [".doc"] = AssetKind.Document, [".docx"] = AssetKind.Document,
        [".xlsx"] = AssetKind.Spreadsheet, [".xls"] = AssetKind.Spreadsheet, [".csv"] = AssetKind.Spreadsheet,
        [".unitypackage"] = AssetKind.UnityPackage,
        [".zip"] = AssetKind.Archive, [".rar"] = AssetKind.Archive, [".7z"] = AssetKind.Archive,
        [".vfx"] = AssetKind.VfxData,
        [".asset"] = AssetKind.UnityData, [".lighting"] = AssetKind.UnityData, [".physicMaterial"] = AssetKind.UnityData,
        [".mask"] = AssetKind.UnityData, [".mixer"] = AssetKind.UnityData, [".playable"] = AssetKind.UnityData,
        [".terrainlayer"] = AssetKind.UnityData, [".preset"] = AssetKind.UnityData, [".asmdef"] = AssetKind.UnityData,
    };

    /// <summary>Files we never index: Unity .meta sidecars (they travel with their asset) and OS junk.</summary>
    public static bool IsIgnored(string fileName)
    {
        var ext = System.IO.Path.GetExtension(fileName);
        if (ext.Equals(".meta", StringComparison.OrdinalIgnoreCase)) return true;
        return fileName.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals("split-manifest.json", StringComparison.OrdinalIgnoreCase) // written by the .blend splitter
            || fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals(".DS_Store", StringComparison.Ordinal)
            || fileName.StartsWith("._", StringComparison.Ordinal);
    }

    public static AssetKind Classify(string path)
    {
        var name = System.IO.Path.GetFileName(path);
        var ext = System.IO.Path.GetExtension(name);
        if (!ByExtension.TryGetValue(ext, out var kind)) return AssetKind.Other;

        if (kind == AssetKind.Model && LooksLikeAnimation(path)) return AssetKind.Animation;
        return kind;
    }

    /// <summary>
    /// FBX files that hold animation clips rather than a mesh. Unity's convention is "Model@Clip.fbx";
    /// packs also commonly put them in an "Animations" folder.
    /// </summary>
    public static bool LooksLikeAnimation(string path)
    {
        var norm = path.Replace('\\', '/');
        var name = System.IO.Path.GetFileNameWithoutExtension(norm);
        if (name.Contains('@')) return true;
        if (name.StartsWith("A_", StringComparison.Ordinal) || name.StartsWith("Anim_", StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var seg in norm.Split('/').SkipLast(1))
        {
            if (seg.Equals("Animations", StringComparison.OrdinalIgnoreCase) || seg.Equals("Animation", StringComparison.OrdinalIgnoreCase)
                || seg.Equals("Anims", StringComparison.OrdinalIgnoreCase) || seg.Equals("Mixamo", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>The sub-folder a kind goes into inside an organised pack (mirrors a typical Unity pack layout).</summary>
    public static string TypeFolder(AssetKind kind) => kind switch
    {
        AssetKind.Model => "Models",
        AssetKind.Texture => "Textures",
        AssetKind.Material => "Materials",
        AssetKind.Animation or AssetKind.AnimatorController => "Animations",
        AssetKind.Prefab => "Prefabs",
        AssetKind.Scene => "Scenes",
        AssetKind.Shader => "Shaders",
        AssetKind.Audio => "Audio",
        AssetKind.Video => "Video",
        AssetKind.Font => "Fonts",
        AssetKind.Script => "Scripts",
        AssetKind.Document or AssetKind.Spreadsheet => "Docs",
        AssetKind.UnityPackage => "UnityPackage",
        AssetKind.Archive => "Archives",
        AssetKind.SourceArt => "Source",
        AssetKind.VfxData => "VFX",
        AssetKind.UnityData => "Data",
        _ => "Misc",
    };

    /// <summary>Folder names that only describe the file type, so they can be dropped when re-filing.</summary>
    public static readonly HashSet<string> NoiseFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Source", "Source_Files", "SourceFiles", "Source Files", "FBX", "FBXs", "Models", "Model", "Meshes", "Mesh",
        "Textures", "Texture", "Materials", "Material", "Animations", "Animation", "Anims", "Prefabs", "Prefab",
        "Audio", "Sounds", "Sound", "SFX", "WAV", "WAVs", "Assets", "Docs", "Documentation", "Shaders", "Scenes",
        "Fonts", "Scripts", "Misc", "Data", "UnityPackage", "Unity", "Archives", "OBJ", "Images", "PNG", "TGA",
    };

    public static bool IsPreviewableImage(string ext) => ext.ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".tga" or ".dds" or ".webp";
    public static bool IsPreviewableModel(string ext) => ext.ToLowerInvariant() is ".fbx" or ".obj" or ".dae" or ".gltf" or ".glb" or ".3ds" or ".stl" or ".ply";
    public static bool IsText(string ext) => ext.ToLowerInvariant() is ".txt" or ".md" or ".csv" or ".json" or ".cs" or ".shader" or ".hlsl" or ".mat" or ".prefab" or ".asset" or ".html" or ".htm";
}
