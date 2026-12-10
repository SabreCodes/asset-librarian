namespace AssetLibrarian.Core.Model;

/// <summary>
/// A pack is a group of assets that came together (one download, one zip, one .unitypackage).
/// Licence and vendor live at pack level because that's how they're sold.
/// </summary>
public sealed class PackInfo
{
    /// <summary>Stable key. Defaults to the pack's folder or file path relative to the library root.</summary>
    public string Key { get; set; } = "";

    /// <summary>Human name, e.g. "POLYGON Christmas". Editable in the app.</summary>
    public string Name { get; set; } = "";

    public string Vendor { get; set; } = "Unknown";

    /// <summary>Where the pack came from (site or store), e.g. "OpenGameArt". Set by the import review.</summary>
    public string? Origin { get; set; }

    /// <summary>Licence label, e.g. "Synty EULA", "CC0". Editable.</summary>
    public string Licence { get; set; } = "Unknown";

    /// <summary>Main area: 3D, Audio, VFX, 2D, Mixed.</summary>
    public string Domain { get; set; } = "Mixed";

    /// <summary>"Folder", "Zip", "UnityPackage" or "File".</summary>
    public string SourceType { get; set; } = "Folder";

    public string? Notes { get; set; }

    /// <summary>The licence file the licence was read from (library path, with " › inner/path" for one inside a zip).</summary>
    public string? LicenceFile { get; set; }

    /// <summary>True once the user has edited the fields so rescans won't overwrite them.</summary>
    public bool UserEdited { get; set; }

    public int FileCount { get; set; }
    public long TotalBytes { get; set; }

    /// <summary>Your choice for "everything in this pack is source files" (null: let the app decide, see <see cref="SourceOnlyGuess"/>).</summary>
    public bool? SourceOnly { get; set; }

    /// <summary>The scan's guess: the pack came from a source-files download ("X_SourceFiles.zip") and has no Unity package.</summary>
    public bool SourceOnlyGuess { get; set; }

    /// <summary>Every file of the pack (apart from Unity packages) is listed on the Source page, not in the Library.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsSourceOnly => SourceOnly ?? SourceOnlyGuess;
}

/// <summary>The whole catalogue as stored on disk.</summary>
public sealed class Catalogue
{
    public int SchemaVersion { get; set; } = 1;
    public string LibraryRoot { get; set; } = "";
    public DateTime LastScanUtc { get; set; }
    public List<AssetRecord> Assets { get; set; } = new();
    public List<PackInfo> Packs { get; set; } = new();
    /// <summary>Base assets with their related files, saved by the import review or by hand.</summary>
    public List<AssetGroup> Groups { get; set; } = new();
    /// <summary>Every archive/.blend imported into this library, and what it became.</summary>
    public List<ImportedPack> Imported { get; set; } = new();
    /// <summary>Which licence file in _Licenses covers which files. Follows moves, so it survives tidy-ups.</summary>
    public List<LicenceLink> LicenceLinks { get; set; } = new();

    public Dictionary<string, PackInfo> PackIndex() =>
        Packs.GroupBy(p => p.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
}
