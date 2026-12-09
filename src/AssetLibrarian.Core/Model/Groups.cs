namespace AssetLibrarian.Core.Model;

/// <summary>
/// One "thing you'd use": a base asset (model, prefab, sound...) plus the files it needs (textures, materials).
/// The library list shows the base asset only; the related files travel with it to projects.
/// </summary>
public sealed class AssetGroup
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    /// <summary>Asset id (see <see cref="AssetRecord.Id"/>) of the base asset.</summary>
    public string MainId { get; set; } = "";
    /// <summary>Asset ids of the files it needs.</summary>
    public List<string> RelatedIds { get; set; } = new();
    /// <summary>Alternative texture sets the preview can swap between (e.g. two paper textures for the same scroll).</summary>
    public List<TextureVariant>? Variants { get; set; }
    /// <summary>Colours on one texture sheet (atlas): the same mesh shows another square of the sheet per colour.
    /// The mesh's UVs sit on the sheet's first square (offset 0,0); each colour is a texture offset.</summary>
    public List<AtlasColour>? Colours { get; set; }
    /// <summary>Other meshes of the same thing (e.g. the open version of a closed book), sharing its textures and colours.</summary>
    public List<ShapeVariant>? Shapes { get; set; }
    /// <summary>Textures known to be maps (normal, specular...) by asset id, e.g. found by how they look during a .blend
    /// import when the file name doesn't say. Value: the <see cref="Preview.MapKind"/> name.</summary>
    public Dictionary<string, string>? MapKinds { get; set; }
    /// <summary>Id of the <see cref="ImportedPack"/> it came from, when imported through the review.</summary>
    public string? PackId { get; set; }
    /// <summary>True once a person confirmed or edited it; automatic grouping never overwrites it.</summary>
    public bool Confirmed { get; set; }
}

/// <summary>One colour of an atlas model: the texture offset (Unity material Offset, Tiling 1,1) that shows it.</summary>
public sealed class AtlasColour
{
    public string Name { get; set; } = "";
    public double U { get; set; }
    public double V { get; set; }
}

/// <summary>Another mesh of the same asset (e.g. "Open"), by asset id.</summary>
public sealed class ShapeVariant
{
    public string Name { get; set; } = "";
    public string AssetId { get; set; } = "";
}

public sealed class TextureVariant
{
    public string Name { get; set; } = "";
    public List<string> TextureIds { get; set; } = new();
}

/// <summary>An archive or .blend that was imported: where it came from and what it became, even after its files were spread out.</summary>
public sealed class ImportedPack
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Vendor { get; set; } = "Unknown";
    /// <summary>Where the pack came from (site or store), e.g. "OpenGameArt".</summary>
    public string? Origin { get; set; }
    public string Licence { get; set; } = "Unknown";
    public string? LicenceFile { get; set; }
    /// <summary>File name of the original archive, e.g. "Synty - POLYGON Xmas.zip".</summary>
    public string SourceName { get; set; } = "";
    public long SourceBytes { get; set; }
    public DateTime ImportedUtc { get; set; }
    /// <summary>Library path of the kept original archive, or null if it wasn't kept.</summary>
    public string? KeptArchive { get; set; }
    /// <summary>Library paths of every file the import produced.</summary>
    public List<string> Files { get; set; } = new();
    public List<string> Tags { get; set; } = new();
    /// <summary>Optional cover picture (library path), e.g. the pack's ICON.png.</summary>
    public string? Cover { get; set; }
}

/// <summary>A licence file (normally in _Licenses) and the library files it covers.</summary>
public sealed class LicenceLink
{
    /// <summary>Library path of the licence file, e.g. "_Licenses/Sonniss GDC licence.txt".</summary>
    public string File { get; set; } = "";
    /// <summary>Short licence name shown in the app, e.g. "Sonniss GDC licence", "CC0".</summary>
    public string Label { get; set; } = "Unknown";
    public string? Vendor { get; set; }
    /// <summary>Library paths of the files this licence covers (kept up to date when files move).</summary>
    public List<string> Members { get; set; } = new();
}
