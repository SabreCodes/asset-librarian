using System.Text.Json.Serialization;

namespace AssetLibrarian.Core.Model;

/// <summary>What sort of asset a file is. Decided from its extension (see <see cref="Scanning.Classifier"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AssetKind>))]
public enum AssetKind
{
    Other,
    Model,
    Texture,
    Material,
    Animation,
    AnimatorController,
    Prefab,
    Scene,
    Shader,
    Audio,
    Video,
    Font,
    Script,
    Document,
    Spreadsheet,
    UnityPackage,
    Archive,
    SourceArt,
    VfxData,
    UnityData,
}

/// <summary>
/// One asset in the catalogue. Either a loose file on disk, or an entry inside a
/// container (.zip / .unitypackage) that has not been extracted.
/// </summary>
public sealed class AssetRecord
{
    /// <summary>Stable id: "rel/path" for loose files, "container::inner/path" for entries in containers.</summary>
    public string Id { get; set; } = "";

    /// <summary>Path relative to the library root, using '/' separators. For container entries this is the container's path.</summary>
    public string Path { get; set; } = "";

    /// <summary>For entries inside a zip or .unitypackage: the path inside it. Null for loose files.</summary>
    public string? InnerPath { get; set; }

    public string Name { get; set; } = "";
    public string Extension { get; set; } = "";
    public AssetKind Kind { get; set; }
    public long Size { get; set; }
    public DateTime Modified { get; set; }

    /// <summary>Key of the pack this asset belongs to (see <see cref="PackInfo.Key"/>).</summary>
    public string PackKey { get; set; } = "";

    /// <summary>Unity GUID for entries inside .unitypackage files.</summary>
    public string? UnityGuid { get; set; }

    /// <summary>GUIDs this asset references (prefabs, materials, scenes inside .unitypackages).</summary>
    public List<string>? DependsOnGuids { get; set; }

    /// <summary>Texture file names an FBX mentions internally.</summary>
    public List<string>? ReferencedFiles { get; set; }

    /// <summary>Cheap hash: size + first/last 64 KB. Only computed when another file has the same size.</summary>
    public string? QuickHash { get; set; }

    /// <summary>Full SHA-256 content hash. Computed for container entries, and for loose files whose quick hash collides.</summary>
    public string? FullHash { get; set; }

    /// <summary>CRC32 reported by a zip, used to match zip entries against loose files.</summary>
    public uint? Crc32 { get; set; }

    public int? Width { get; set; }
    public int? Height { get; set; }
    public double? DurationSeconds { get; set; }
    public int? SampleRate { get; set; }
    public int? Channels { get; set; }

    public List<string> Tags { get; set; } = new();

    /// <summary>Which of <see cref="Tags"/> Smart Tagging added (so they can be shown, removed or all reverted). Null when none.</summary>
    public List<string>? SmartTags { get; set; }

    /// <summary>Smart tags the user removed from this asset: Smart Tagging won't suggest them here again.</summary>
    public List<string>? RejectedSmartTags { get; set; }

    [JsonIgnore] public bool IsInContainer => InnerPath != null;

    [JsonIgnore]
    public string DisplayPath => InnerPath == null ? Path : $"{Path} › {InnerPath}";

    public static string MakeId(string path, string? inner) => inner == null ? path : $"{path}::{inner}";
}
