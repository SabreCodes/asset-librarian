using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using AssetLibrarian.Core.Export;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;

namespace AssetLibrarian.App.ViewModels;

public partial class AssetItem : ObservableObject
{
    public AssetItem(AssetRecord record, PackInfo? pack, LibraryView? view = null)
    {
        Record = record;
        Pack = pack;
        View = view;
        Group = view?.Groups?.GroupFor(record.Id);
    }

    public AssetRecord Record { get; }
    public PackInfo? Pack { get; }
    /// <summary>The library this asset is in.</summary>
    public LibraryView? View { get; }
    /// <summary>Its group (base asset + related files), if it is a base asset.</summary>
    public AssetGroup? Group { get; }
    public string RelatedBadge => RelatedIds.Count > 0 ? $"+{RelatedIds.Count} related" : "";
    /// <summary>"3 variations · 16 colours": shows at a glance that the asset has options.</summary>
    public string VariantBadge
    {
        get
        {
            var parts = new List<string>();
            if (Group?.Shapes is { Count: > 0 } s) parts.Add($"{s.Count + 1} variations");
            if (Group?.Colours is { Count: > 1 } c) parts.Add($"{c.Count} colours");
            return string.Join(" · ", parts);
        }
    }
    public string TagText => string.Join(", ", Record.Tags);
    public string Name => Record.Name;
    public string KindText => Record.Kind.ToString();
    public string SizeText => CatalogueExporter.Bytes(Record.Size);
    public string PackText => (Pack?.Name ?? Record.PackKey) + (View is { ShowName: true } v ? $" · {v.Entry.Name}" : "");
    public string Where => Record.InnerPath != null ? "in " + System.IO.Path.GetFileName(Record.Path) : System.IO.Path.GetDirectoryName(Record.Path)?.Replace('\\', '/') ?? "";
    public string Extra => Record switch
    {
        { Width: int w, Height: int h } => $"{w}×{h}",
        { DurationSeconds: double d } => d < 60 ? $"{d:0.0}s" : $"{(int)d / 60}:{(int)d % 60:00}",
        _ => "",
    };
    public string Icon => GlyphFor(Record.Kind);
    public static string GlyphFor(AssetKind kind) => kind switch
    {
        AssetKind.Model => "🧊", AssetKind.Texture => "🖼", AssetKind.Audio => "🔊", AssetKind.Animation => "🏃",
        AssetKind.Material => "🎨", AssetKind.Prefab => "📦", AssetKind.UnityPackage => "🎁", AssetKind.Archive => "🗜",
        AssetKind.Document or AssetKind.Spreadsheet => "📄", AssetKind.Shader => "✨", AssetKind.Scene => "🗺",
        AssetKind.SourceArt => "🛠", _ => "•",
    };

    [ObservableProperty] private Bitmap? _thumbnail;
    public bool ThumbnailRequested { get; set; }

    // ---------- Rows that open in the list ----------
    /// <summary>0 for a top-level row, 1 for a file inside an opened package, 2 for a texture under a model in a package.</summary>
    public int Depth { get; init; }
    /// <summary>True when the row sits under a pack heading, so it's indented one step more.</summary>
    public bool UnderPack { get; init; }
    public Avalonia.Thickness Indent => new((Depth + (UnderPack ? 1 : 0)) * 26, 0, 0, 0);
    /// <summary>For a package: the files inside it that passed the filters (shown when it's open).</summary>
    public IReadOnlyList<AssetRecord>? Kids { get; init; }
    /// <summary>True for a package or archive (it opens to show its files, not its textures).</summary>
    public bool IsPackage => Kids != null;
    /// <summary>Ids of what a model needs (textures, materials), shown under it when it's opened.</summary>
    public IReadOnlyList<string> RelatedIds => _relatedIds ??= Group == null ? Array.Empty<string>()
        : Group.RelatedIds.Concat(Group.Variants?.SelectMany(v => v.TextureIds) ?? Enumerable.Empty<string>())
               .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    private IReadOnlyList<string>? _relatedIds;
    public bool CanOpen => IsPackage ? Kids!.Count > 0 : RelatedIds.Count > 0;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Chevron))] private bool _isOpen;
    public string Chevron => IsOpen ? "▾" : "▸";
    public string InsideText => IsPackage && Kids!.Count > 0 ? $"{Kids.Count:N0} inside" : "";
    public string OpenTip => IsPackage ? "Show or hide the files inside this package" : "Show or hide the textures and materials it uses";
}

/// <summary>A pack heading in the Library list. Clicking it shows or hides the pack's files.</summary>
public partial class PackRow : ObservableObject
{
    public PackRow(PackGroup group, PackInfo? info, LibraryView? view)
    {
        Group = group; Info = info; View = view; _isOpen = group.Open;
        var inside = group.Files.Sum(f => (long)f.Inside);
        CountText = (group.Files.Count == 1 ? "1 item" : $"{group.Files.Count:N0} items") + (inside > 0 ? $" · {inside:N0} inside packages" : "");
    }
    public PackGroup Group { get; }
    public PackInfo? Info { get; }
    public LibraryView? View { get; }
    public string Name => Info?.Name is { Length: > 0 } n ? n : Group.Files[0].Record.PackKey is { Length: > 0 } k ? k : "Not in a pack";
    public string CountText { get; }
    public string Sub => string.Join(" · ", new[] { Info?.Vendor, View is { ShowName: true } v ? v.Entry.Name : null }.Where(s => !string.IsNullOrEmpty(s)));
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Chevron))] private bool _isOpen;
    public string Chevron => IsOpen ? "▾" : "▸";
}

public partial class PackItem : ObservableObject
{
    public PackItem(PackInfo? info, string label, LibraryView? view = null, bool parked = false)
    {
        Parked = parked;
        Info = info;
        _label = label;
        View = view;
    }
    public PackInfo? Info { get; }
    public LibraryView? View { get; }
    /// <summary>A pack that only has .blend files parked in _Blend Sources: listed on the Source page, not in the catalogue,
    /// so its details can't be edited.</summary>
    public bool Parked { get; }
    [ObservableProperty] private string _label;
    public string Sub => Info == null ? "" : $"{Info.Vendor} · {Info.Domain} · {Info.SourceType} · {CatalogueExporter.Bytes(Info.TotalBytes)}" + (View is { ShowName: true } v ? $" · {v.Entry.Name}" : "");
}

public partial class PlannedMoveItem : ObservableObject
{
    public PlannedMoveItem(PlannedMove m) { Move = m; _include = m.Include; }
    public PlannedMove Move { get; }
    public string From => Move.From;
    public string To => Move.To;
    [ObservableProperty] private bool _include;
    partial void OnIncludeChanged(bool value) => Move.Include = value;
}

public partial class DeleteItem : ObservableObject
{
    public DeleteItem(DeleteCandidate c) { Candidate = c; }
    public DeleteCandidate Candidate { get; }
    public string Path => Candidate.Path;
    public string Reason => Candidate.Reason;
    public string Size => CatalogueExporter.Bytes(Candidate.Size);
    public bool CanTick => Candidate.Status == DeleteCandidateStatus.Ready;
    public string StatusText => Candidate.Status switch
    {
        DeleteCandidateStatus.Ready => "",
        DeleteCandidateStatus.InsideContainer => "inside a package, can't delete on its own",
        DeleteCandidateStatus.Missing => "not found",
        DeleteCandidateStatus.AlreadyQuarantined => "already in _ToDelete",
        _ => "",
    };
    [ObservableProperty] private bool _approved;
    partial void OnApprovedChanged(bool value) => Candidate.Approved = value && CanTick;
}


/// <summary>One open asset library: where it is, its catalogue, and the relations/groups worked out from it.</summary>
public sealed class LibraryView
{
    public LibraryView(LibraryEntry entry) { Entry = entry; Paths = new LibraryPaths(entry.Root); }
    public LibraryEntry Entry { get; }
    public LibraryPaths Paths { get; }
    public Catalogue? Catalogue { get; set; }
    public AssetLibrarian.Core.Organising.RelationFinder? Relations { get; private set; }
    public AssetLibrarian.Core.Organising.GroupIndex? Groups { get; private set; }
    /// <summary>True when several libraries are shown together, so items say which library they're in.</summary>
    public bool ShowName { get; set; }
    /// <summary>The .blend files parked in _Blend Sources (not in the catalogue), listed on the Source page.</summary>
    public List<AssetRecord> BlendSources { get; private set; } = new();

    /// <summary>Packs whose files are all source files (see <see cref="PackInfo.IsSourceOnly"/>).</summary>
    public HashSet<string> SourcePacks { get; private set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Packs with at least one file on the Source page / in the Library, so each page's pack list only offers packs it can show.</summary>
    public HashSet<string> PacksWithSource { get; private set; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> PacksWithLibraryFiles { get; private set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether each file is a source file, worked out once (it splits the path into folder names, and the Library
    /// asks for every file on every search). Kept with the path it was worked out for, so a moved file is checked again.
    /// Safe to read from the background search.</summary>
    private System.Collections.Concurrent.ConcurrentDictionary<AssetRecord, (string Path, string? Inner, bool Source)> _isSource = new(ReferenceEqualityComparer.Instance);

    public bool IsSource(AssetRecord a)
    {
        var path = a.Path; var inner = a.InnerPath;
        if (_isSource.TryGetValue(a, out var c) && ReferenceEquals(c.Path, path) && ReferenceEquals(c.Inner, inner)) return c.Source;
        var src = AssetLibrarian.Core.Scanning.SourceFiles.IsSource(a, SourcePacks);
        _isSource[a] = (path, inner, src);
        return src;
    }

    /// <summary>Works out which packs are source-only and which packs each page can show. Call after a pack's "all source files" choice changes.</summary>
    public void RefreshSourceKeys()
    {
        PacksWithSource = new(StringComparer.OrdinalIgnoreCase);
        PacksWithLibraryFiles = new(StringComparer.OrdinalIgnoreCase);
        if (Catalogue == null) { SourcePacks = new(StringComparer.OrdinalIgnoreCase); return; }
        AssetLibrarian.Core.Scanning.SourceFiles.MarkSourcePacks(Catalogue); // also for catalogues saved before the guess existed
        SourcePacks = AssetLibrarian.Core.Scanning.SourceFiles.SourcePackKeys(Catalogue);
        _isSource = new(ReferenceEqualityComparer.Instance); // a pack's "all source files" choice may have changed
        foreach (var a in Catalogue.Assets)
        {
            if (AssetLibrarian.Core.Scanning.PackDetector.InQuarantine(a.Path)) continue;
            if (IsSource(a)) PacksWithSource.Add(a.PackKey); else PacksWithLibraryFiles.Add(a.PackKey);
        }
        foreach (var a in BlendSources) PacksWithSource.Add(a.PackKey);
    }

    /// <summary>Catalogue files by id, made when first needed (opening a model's textures in the list).</summary>
    public AssetRecord? ById(string id)
    {
        var cat = Catalogue;
        if (cat == null) return null;
        // One field holds the catalogue and its index together, so the background search never pairs one with the other's.
        var idx = _byId;
        if (idx == null || idx.Value.Of != cat)
            _byId = idx = (cat, cat.Assets.ToArray().GroupBy(a => a.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase));
        return idx.Value.ById.GetValueOrDefault(id);
    }
    private (Catalogue Of, Dictionary<string, AssetRecord> ById)? _byId;

    public void Rebuild()
    {
        _byId = null;
        try { BlendSources = Directory.Exists(Paths.Root) ? AssetLibrarian.Core.Scanning.SourceFiles.ListBlendSources(Paths) : new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { BlendSources = new(); }
        RefreshSourceKeys();
        Relations = Catalogue == null ? null : new AssetLibrarian.Core.Organising.RelationFinder(Catalogue);
        Groups = Catalogue == null || Relations == null ? null : new AssetLibrarian.Core.Organising.GroupIndex(Catalogue, Relations);
    }
}

public sealed class LibraryChoice
{
    public LibraryChoice(LibraryEntry? entry, string label) { Entry = entry; Label = label; }
    /// <summary>Null for "All libraries".</summary>
    public LibraryEntry? Entry { get; }
    public string Label { get; }
    public override string ToString() => Label;
}
