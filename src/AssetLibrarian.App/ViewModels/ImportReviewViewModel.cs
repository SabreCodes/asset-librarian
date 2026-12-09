using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetLibrarian.App.Services;
using AssetLibrarian.Core.Export;
using AssetLibrarian.Core.Import;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using AssetLibrarian.Core.Preview;
using AssetLibrarian.Core.Scanning;

namespace AssetLibrarian.App.ViewModels;

/// <summary>One file in the pack being reviewed. The tick box decides if it's imported.</summary>
public partial class ReviewEntryItem : ObservableObject
{
    public ReviewEntry Entry { get; }
    private readonly Action _changed;
    public ReviewEntryItem(ReviewEntry e, Action changed) { Entry = e; _include = e.Include; _changed = changed; }
    [ObservableProperty] private bool _include;
    partial void OnIncludeChanged(bool value) { Entry.Include = value; _changed(); }
    /// <summary>Picks up a tick changed on the entry itself (e.g. by "Only .fbx").</summary>
    public void Sync() { if (_include != Entry.Include) { _include = Entry.Include; OnPropertyChanged(nameof(Include)); } }
    public string Inner => Entry.Inner;
    public string SizeText => CatalogueExporter.Bytes(Entry.Size);
    private string? _variationOf;
    /// <summary>Shows "variation of X" next to a model linked during the review.</summary>
    public void RefreshRole(PackReview r)
    {
        var owner = r.Shapes.FirstOrDefault(kv => kv.Value.Contains(Entry.Path, StringComparer.OrdinalIgnoreCase)).Key;
        var n = r.Shapes.GetValueOrDefault(Entry.Path)?.Count(p => r.Entries.Any(e => e.Include && e.Path.Equals(p, StringComparison.OrdinalIgnoreCase))) ?? 0;
        var text = owner != null ? "↳ variation of " + System.IO.Path.GetFileNameWithoutExtension(owner) : n > 0 ? $"Model · {n + 1} variations" : null;
        if (text != _variationOf) { _variationOf = text; OnPropertyChanged(nameof(RoleText)); }
    }
    public string RoleText => _variationOf ?? Entry.Role switch
    {
        EntryRole.Licence => "📜 licence",
        EntryRole.Link => "🔗 link / donation note",
        EntryRole.Source => "🛠 source file",
        _ when Entry.Kind == AssetKind.Texture && TextureGuess.KindOf(Entry.Name) is var k && k != MapKind.Colour => "Texture · " + TextureGuess.Describe(k),
        _ => Entry.Kind.ToString(),
    };
}

/// <summary>A collapsible section of the import review's file list ("Models", "Textures"...), with its ticked count.</summary>
public partial class EntrySection : ObservableObject
{
    private readonly ImportReviewViewModel _owner;
    public EntrySection(ImportReviewViewModel owner, string name, IEnumerable<ReviewEntryItem> items)
    {
        _owner = owner; Name = name;
        foreach (var i in items) Items.Add(i);
    }
    public string Name { get; }
    public ObservableCollection<ReviewEntryItem> Items { get; } = new();
    [ObservableProperty] private bool _isExpanded = true;
    public string Header => $"{Name}    Selected: {Items.Count(i => i.Include)}/{Items.Count}";
    public void Recount() => OnPropertyChanged(nameof(Header));

    /// <summary>The ticked file in this section; picking one clears the other sections' picks.</summary>
    private ReviewEntryItem? _selected;
    public ReviewEntryItem? Selected
    {
        get => _selected;
        set { if (SetProperty(ref _selected, value) && value != null) _owner.SelectFrom(this, value); }
    }
    public void ClearSelection() { _selected = null; OnPropertyChanged(nameof(Selected)); }

    [RelayCommand] private void TickAll() { foreach (var i in Items) i.Include = true; }
    [RelayCommand] private void TickNone() { foreach (var i in Items) i.Include = false; }
}

/// <summary>A model in the pack that can be ticked as a variation of the selected model.</summary>
public partial class VariantPickItem : ObservableObject
{
    private readonly Action<VariantPickItem> _changed;
    public VariantPickItem(ReviewEntry e, bool suggested, bool ticked, Action<VariantPickItem> changed)
    {
        Entry = e; Suggested = suggested; _ticked = ticked; _changed = changed;
    }
    public ReviewEntry Entry { get; }
    public string Name => Entry.Inner;
    public bool Suggested { get; }
    public string Hint => Suggested ? "suggested" : "";
    [ObservableProperty] private bool _ticked;
    partial void OnTickedChanged(bool value) => _changed(this);
}

/// <summary>"Only .fbx": keeps one format where a model comes in several.</summary>
public sealed record FormatButton(string Text, string Tip, System.Windows.Input.ICommand Command);

/// <summary>A clickable suggestion (an author name or a site) from the pack's readme.</summary>
public sealed record SuggestionChip(string Text, string Tip, System.Windows.Input.ICommand Command)
{
    public object Self => this;
}

/// <summary>
/// The import review: one pack at a time, with counts, place, tags, licence and previews.
/// Nothing changes on disk until "Import this pack".
/// </summary>
public partial class ImportReviewViewModel : DialogBase, IModelPreviewTarget
{
    private readonly MainViewModel _main;
    private readonly List<(string Label, Func<PackReview> Load)> _queue;
    private int _index = -1;
    private readonly LibraryPaths _paths;
    private readonly Catalogue _cat;
    public PackReview? Review { get; private set; }
    private readonly List<string> _done = new();
    public IReadOnlyList<string> Done => _done;

    public ObservableCollection<ReviewEntryItem> Entries { get; } = new();
    public ObservableCollection<EntrySection> Sections { get; } = new();
    [ObservableProperty] private bool _showKeepArchive = true;
    [ObservableProperty] private string _keepArchiveHeading = "Original archive";
    public ObservableCollection<FormatButton> FormatButtons { get; } = new();
    [ObservableProperty] private string _formatText = "";

    internal void SelectFrom(EntrySection section, ReviewEntryItem item)
    {
        foreach (var s in Sections.Where(s => s != section)) s.ClearSelection();
        Selected = item;
    }

    private void BuildSections()
    {
        Sections.Clear();
        foreach (var g in Entries.GroupBy(e => FormatChoice.Section(e.Entry))
                     .OrderBy(g => Array.IndexOf(FormatChoice.SectionOrder, g.Key)))
            Sections.Add(new EntrySection(this, g.Key, g));
        FormatButtons.Clear();
        var formats = Review == null ? new() : FormatChoice.Formats(Review.Entries);
        foreach (var (ext, count) in formats)
        {
            var x = ext;
            FormatButtons.Add(new FormatButton($"Only {x}", $"Where a model comes in several formats, keep the {x} and untick the others",
                new RelayCommand(() => KeepOnlyFormat(x))));
        }
        FormatText = formats.Count > 1 ? $"Some models come in {formats.Count} formats ({string.Join(", ", formats.Select(f => $"{f.Count} {f.Ext}"))}). Keep one:" : "";
    }

    private void KeepOnlyFormat(string ext)
    {
        if (Review == null) return;
        FormatChoice.KeepOnly(Review.Entries, ext);
        foreach (var e in Entries) e.Sync();
        Refresh();
    }
    public string[] Domains => PackDetector.Domains;
    public string[] LicenceChoices { get; } = LicenceStore.Templates.Select(t => t.Label).ToArray();

    [ObservableProperty] private string _header = "";
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _vendor = "";
    [ObservableProperty] private string _domain = "Mixed";
    [ObservableProperty] private string _tagsText = "";
    [ObservableProperty] private string _destination = "";
    [ObservableProperty] private string _countsText = "";
    [ObservableProperty] private string _skippedText = "";
    [ObservableProperty] private string _spaceText = "";
    [ObservableProperty] private string? _blocker;
    [ObservableProperty] private string _resultText = "";

    // Licence
    [ObservableProperty] private bool _licenceFound;
    [ObservableProperty] private string _licenceFoundText = "";
    [ObservableProperty] private string? _licenceExcerpt;
    [ObservableProperty] private string _licencePickedText = "";
    [ObservableProperty] private string? _buildLabel;
    [ObservableProperty] private string _buildNotes = "";
    [ObservableProperty] private bool _buildConfirmed;
    [ObservableProperty] private string _licenceSummary = "";
    [ObservableProperty] private string _buildSummary = "";
    [ObservableProperty] private Uri? _buildUrl;

    // What the readme said
    public ObservableCollection<SuggestionChip> AuthorChips { get; } = new();
    public ObservableCollection<SuggestionChip> SiteChips { get; } = new();
    [ObservableProperty] private bool _hasAuthorChips;
    [ObservableProperty] private bool _hasSiteChips;
    [ObservableProperty] private string _origin = "";
    [ObservableProperty] private string? _readmeLicenceText;
    [ObservableProperty] private string? _readmeWarning;
    [ObservableProperty] private string? _readmeNote;

    // Source files
    [ObservableProperty] private bool _askSource;
    [ObservableProperty] private bool _keepSource;
    [ObservableProperty] private bool _discardSource;
    [ObservableProperty] private string _sourceText = "";

    [ObservableProperty] private bool _keepArchive;
    [ObservableProperty] private string _keepArchiveText = "";

    // Preview
    [ObservableProperty] private ReviewEntryItem? _selected;
    [ObservableProperty] private Bitmap? _previewImage;
    [ObservableProperty] private string? _previewText;

    public ImportReviewViewModel(MainViewModel main, List<string> archives)
        : this(main, archives.Select(a => (Path.GetFileName(a), (Func<PackReview>)(() => PackImporter.Analyse(a, main.Settings.AuthorAliases)))).ToList()) { }

    /// <summary>Packs already prepared elsewhere (e.g. a .blend after its grouping screen).</summary>
    public ImportReviewViewModel(MainViewModel main, List<(string Label, Func<PackReview> Load)> packs)
    {
        _main = main;
        _queue = packs;
        _paths = main.Paths!;
        _cat = main.Catalogue!;
        _audio.Stopped += () => Avalonia.Threading.Dispatcher.UIThread.Post(() => IsPlaying = false);
        CloseRequested += StopSound;
        Next();
    }

    // ---------- Sound preview ----------
    private readonly AudioPlayer _audio = new();
    private string? _soundFile;
    [ObservableProperty] private bool _isAudioPreview;
    [ObservableProperty] private bool _isPlaying;
    [ObservableProperty] private string? _soundFacts;
    public string PlayText => IsPlaying ? "■ Stop" : "▶ Play";
    partial void OnIsPlayingChanged(bool value) => OnPropertyChanged(nameof(PlayText));

    private void StopSound() { _audio.Stop(); IsPlaying = false; }

    [RelayCommand]
    private void PlaySound()
    {
        if (IsPlaying) { StopSound(); return; }
        if (_soundFile == null) return;
        if (!_audio.IsSupported) { SoundFacts = (SoundFacts ?? "") + "\nSound playback works on Windows."; return; }
        try { _audio.Play(_soundFile); IsPlaying = true; }
        catch (Exception e) { SoundFacts = "Can't play this file: " + e.Message; }
    }

    public bool CanImport => Blocker == null && !_busy;
    private bool _busy;

    private void Next()
    {
        StopSound(); IsAudioPreview = false;
        PreviewImage = null; PreviewText = null; Entries.Clear();
        while (++_index < _queue.Count)
        {
            try { Review = _queue[_index].Load(); break; }
            catch (Exception ex) { _done.Add($"⚠ {_queue[_index].Label}: couldn't read it ({ex.Message})"); }
        }
        if (_index >= _queue.Count) { Finish(); return; }
        var r = Review!;
        var label = r.IsLoose ? $"{r.Entries.Count} picked file(s)" + (r.ExistingPackId != null ? $", added to {r.Name}" : "") : Path.GetFileName(r.OriginalPath ?? r.SourcePath);
        Header = $"Pack {_index + 1} of {_queue.Count}:  {label}  ({CatalogueExporter.Bytes(r.SourceBytes)})"
                 + (r.Groups.Count > 0 ? $"  ·  {r.Groups.Count} model(s) from the grouping screen" : "");
        _name = r.Name; _vendor = r.Vendor; _domain = r.Domain; _origin = r.Origin ?? "";
        _tagsText = string.Join(", ", r.Tags);
        OnPropertyChanged(nameof(Name)); OnPropertyChanged(nameof(Vendor)); OnPropertyChanged(nameof(Domain)); OnPropertyChanged(nameof(TagsText)); OnPropertyChanged(nameof(Origin));
        ShowReadme(r);
        foreach (var e in r.Entries.Where(e => e.Role != EntryRole.Junk).OrderBy(e => e.Role == EntryRole.Asset ? 1 : 0).ThenBy(e => e.Inner, StringComparer.OrdinalIgnoreCase))
            Entries.Add(new ReviewEntryItem(e, Refresh));
        BuildSections();
        int junk = r.Entries.Count(e => e.Role == EntryRole.Junk);
        SkippedText = junk > 0 ? $"🧹 {junk} Mac/Windows junk file(s) (__MACOSX, ._ files, .DS_Store) will be left out." : "";

        LicenceFound = r.LicenceEntry != null;
        LicenceFoundText = LicenceFound ? $"Found {Path.GetFileName(r.LicenceEntry)}: {r.Licence}" : "";
        LicenceExcerpt = r.LicenceText is { } t ? (t.Length > 1200 ? t[..1200] + "\n..." : t) : null;
        LicencePickedText = "";
        _buildLabel = LicenceChoices.FirstOrDefault(l => l == r.Licence) ?? (r.Licence switch
        {
            var x when x.StartsWith("CC0", StringComparison.OrdinalIgnoreCase) => "CC0 (public domain)",
            var x when x.Contains("Asset Store", StringComparison.OrdinalIgnoreCase) => "Unity Asset Store EULA",
            var x when x.StartsWith("Synty", StringComparison.OrdinalIgnoreCase) => "Synty EULA",
            var x when x.StartsWith("Sonniss", StringComparison.OrdinalIgnoreCase) => "Sonniss GDC licence",
            _ => null,
        });
        _buildNotes = ""; _buildConfirmed = false;
        OnPropertyChanged(nameof(BuildLabel)); OnPropertyChanged(nameof(BuildNotes)); OnPropertyChanged(nameof(BuildConfirmed));

        AskSource = r.HasSource && r.HasUnityPackage;
        _keepSource = false; _discardSource = false;
        OnPropertyChanged(nameof(KeepSource)); OnPropertyChanged(nameof(DiscardSource));
        var src = r.Entries.Where(e => e.Role == EntryRole.Source).ToList();
        SourceText = $"This pack has a Unity package and {src.Count} source file(s) ({CatalogueExporter.Bytes(src.Sum(e => e.Size))}), e.g. FBX and textures for editing in Blender.";

        _keepArchive = false; OnPropertyChanged(nameof(KeepArchive));
        LicencePickedText = r.LicenceFromFile != null ? $"Using {Path.GetFileName(r.LicenceFromFile)} ({r.Licence})" : "";
        if (r.IsLoose)
        {
            var inLib = AssetLibrarian.Core.Import.LooseFiles.Map(r.SourcePath).Values.Count(f => PathSafety.IsInside(f, _paths.Root));
            ShowKeepArchive = inLib > 0;
            KeepArchiveHeading = "Original files";
            KeepArchiveText = $"Keep the {inLib} original file(s) where they are too. Unticked, they move to _ToDelete once copied into the pack (Put back restores them).";
            Refresh();
            return;
        }
        ShowKeepArchive = true; KeepArchiveHeading = "Original archive";
        bool inside = PathSafety.IsInside(r.OriginalPath ?? r.SourcePath, _paths.Root);
        var what = r.OriginalPath != null ? "file" : "archive";
        KeepArchiveText = inside
            ? $"Keep the original {what} in _Archives (uses {CatalogueExporter.Bytes(r.SourceBytes)}). Unticked, it moves to _ToDelete, where you can still get it back."
            : $"Keep a copy of the original {what} in _Archives (needs {CatalogueExporter.Bytes(r.SourceBytes)} more). Unticked, the original stays where it is.";
        Refresh();
    }

    /// <summary>Copies the screen's choices into the review and works out what's still missing.</summary>
    private void Refresh()
    {
        if (Review is not { } r) return;
        r.Name = Name.Trim(); r.Vendor = string.IsNullOrWhiteSpace(Vendor) ? "Unknown" : Vendor.Trim(); r.Domain = Domain;
        r.Origin = string.IsNullOrWhiteSpace(Origin) ? null : Origin.Trim();
        var tpl = LicenceStore.Template(BuildLabel);
        BuildSummary = tpl?.Summary ?? "";
        BuildUrl = tpl?.Url is { } u ? new Uri(u) : null;
        r.Tags = Tags.Parse(TagsText);
        r.KeepArchive = KeepArchive;
        r.Source = !AskSource ? SourceChoice.NotAsked : KeepSource ? SourceChoice.KeepInSourceFolder : DiscardSource ? SourceChoice.Discard : SourceChoice.NotAsked;
        bool fileTicked = r.LicenceEntry != null && r.Entries.Any(e => e.Path == r.LicenceEntry && e.Include);
        if (!fileTicked && r.LicenceFromFile == null && BuildLabel != null)
        {
            r.Licence = BuildLabel;
            r.LicenceConfirmed = BuildConfirmed;
            r.LicenceNotes = BuildNotes;
        }
        else r.LicenceConfirmed = false;
        LicenceSummary = fileTicked ? $"✔ Licence: {r.Licence} (from {Path.GetFileName(r.LicenceEntry)}), saved once in _Licenses"
            : r.LicenceFromFile != null ? $"✔ Licence: {Path.GetFileName(r.LicenceFromFile)} from your PC, copied into _Licenses"
            : r.LicenceConfirmed ? $"✔ Licence: {r.Licence}. A licence file will be written into _Licenses"
            : "✖ No licence yet";
        Destination = $"{r.Destination}" + (r.HasUnityPackage ? $"   ·   Unity packages go to {PackDetector.UnityPackagesFolder}/{OrganisePlanner.Safe(r.Vendor)}" : "");
        var counts = r.CountsByKind();
        CountsText = counts.Count == 0 ? "Nothing ticked." : string.Join(" · ", counts.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Value} {kv.Key}"));
        long need = PackImporter.BytesNeeded(r, _paths);
        string free = "";
        try { free = $" ({CatalogueExporter.Bytes(new DriveInfo(Path.GetPathRoot(_paths.Root)!).AvailableFreeSpace)} free)"; } catch (Exception) { }
        SpaceText = $"Needs {CatalogueExporter.Bytes(need)} on the library drive{free}.";
        Blocker = r.Blocker;
        foreach (var s in Sections) s.Recount();
        OnPropertyChanged(nameof(CanImport));
    }

    partial void OnNameChanged(string value) => Refresh();
    partial void OnVendorChanged(string value) => UpdateCredits();
    partial void OnDomainChanged(string value) => Refresh();
    partial void OnOriginChanged(string value) => UpdateCredits();

    /// <summary>Keeps the Author/ and Vendor/ tags in step with "Who made the pack" and "Came from".</summary>
    private void UpdateCredits()
    {
        var text = string.Join(", ", Tags.WithCredits(Tags.Parse(TagsText), Vendor, Origin));
        if (text != TagsText) TagsText = text; else Refresh();
    }
    partial void OnTagsTextChanged(string value) => Refresh();
    partial void OnBuildLabelChanged(string? value) => Refresh();
    partial void OnBuildNotesChanged(string value) => Refresh();
    partial void OnBuildConfirmedChanged(bool value) => Refresh();
    partial void OnKeepArchiveChanged(bool value) => Refresh();
    partial void OnKeepSourceChanged(bool value) => Refresh();
    partial void OnDiscardSourceChanged(bool value) => Refresh();

    /// <summary>Shows what the pack's readme said: author names and sites to pick, the licence it names, warnings.</summary>
    private void ShowReadme(PackReview r)
    {
        AuthorChips.Clear(); SiteChips.Clear();
        var f = r.Readme;
        foreach (var a in f?.Authors ?? new())
        {
            var name = a.Name;
            AuthorChips.Add(new SuggestionChip(name, $"From the readme: {a.Why}. Click to use it as the author.", new RelayCommand(() => Vendor = name)));
        }
        foreach (var site in f?.Sites ?? new())
        {
            var s = site;
            SiteChips.Add(new SuggestionChip(s, "Mentioned in the readme. Click to record it as where the pack came from.", new RelayCommand(() => Origin = s)));
        }
        HasAuthorChips = AuthorChips.Count > 0;
        HasSiteChips = SiteChips.Count > 0;
        ReadmeWarning = f?.Warning is { } w ? $"⚠ {Path.GetFileName(f.LicenceFile)} says: \"{f.LicenceQuote}\". {w}" : null;
        ReadmeNote = f?.Note;
        ReadmeLicenceText = f?.Licence is { } l && f.Warning == null
            ? $"Found in {Path.GetFileName(f.LicenceFile)}: \"{f.LicenceQuote}\". That's {l}, chosen below: check it and tick to confirm."
            : null;
    }

    [RelayCommand]
    private async Task PickLicenceFile()
    {
        if (_main.Ui == null || Review == null) return;
        var f = await _main.Ui.PickFile("Choose the licence file for this pack (it is copied, the original stays where it is)");
        if (f == null) return;
        Review.LicenceFromFile = f;
        // A licence file with "Asset Librarian licence:" lines names its licence and vendor.
        try
        {
            var (v, l) = PackDetector.ReadHeader(File.ReadAllText(f));
            if (l != null) Review.Licence = l;
            if (v != null && (Vendor == "Unknown" || Vendor.Length == 0)) Vendor = v;
        }
        catch (Exception) { }
        LicencePickedText = $"Using {Path.GetFileName(f)}" + (Review.Licence != "Unknown" ? $" ({Review.Licence})" : "");
        Refresh();
    }

    [RelayCommand]
    private void ClearLicenceFile()
    {
        if (Review == null) return;
        Review.LicenceFromFile = null;
        LicencePickedText = "";
        Refresh();
    }

    partial void OnSelectedChanged(ReviewEntryItem? value)
    {
        _ = ShowPreview(value);
        BuildVariantPicks(value);
    }

    // ---------- Variations: other models that are versions of the selected one ----------

    public ObservableCollection<VariantPickItem> VariantPicks { get; } = new();
    [ObservableProperty] private bool _canPickVariants;
    [ObservableProperty] private string _variantsText = "";
    [ObservableProperty] private string? _variationOf;

    private void BuildVariantPicks(ReviewEntryItem? item)
    {
        VariantPicks.Clear(); CanPickVariants = false; VariationOf = null; VariantsText = "";
        if (Review is not { } r || item?.Entry is not { Kind: AssetKind.Model, Role: EntryRole.Asset } sel) return;
        // Already a variation of another model: say so, with a way to undo it.
        var owner = r.Shapes.FirstOrDefault(kv => kv.Value.Contains(sel.Path, StringComparer.OrdinalIgnoreCase));
        if (owner.Key != null) { VariationOf = $"This is a variation of {Path.GetFileName(owner.Key)}."; return; }
        var mine = r.Shapes.GetValueOrDefault(sel.Path) ?? new();
        var main = new AssetRecord { Id = sel.Path, Name = sel.Name, Path = sel.Path, PackKey = "pack" };
        var others = r.Entries.Where(e => e != sel && e.Include && e.Kind == AssetKind.Model && e.Role == EntryRole.Asset
                                          && !r.Shapes.ContainsKey(e.Path)
                                          && !r.Shapes.Any(kv => kv.Key != sel.Path && kv.Value.Contains(e.Path, StringComparer.OrdinalIgnoreCase)))
            .Select(e => (e, Score: VariantSuggest.Score(main, new AssetRecord { Id = e.Path, Name = e.Name, Path = e.Path, PackKey = "pack" })))
            .OrderByDescending(x => mine.Contains(x.e.Path, StringComparer.OrdinalIgnoreCase)).ThenByDescending(x => x.Score).ThenBy(x => x.e.Inner, StringComparer.OrdinalIgnoreCase)
            .ToList();
        foreach (var (e, score) in others)
            VariantPicks.Add(new VariantPickItem(e, score >= 6, mine.Contains(e.Path, StringComparer.OrdinalIgnoreCase), VariantTicked));
        CanPickVariants = VariantPicks.Count > 0;
        UpdateVariantsText(sel);
    }

    private void VariantTicked(VariantPickItem v)
    {
        if (Review is not { } r || Selected?.Entry is not { } sel) return;
        var list = r.Shapes.TryGetValue(sel.Path, out var l) ? l : r.Shapes[sel.Path] = new();
        if (v.Ticked) { if (!list.Contains(v.Entry.Path, StringComparer.OrdinalIgnoreCase)) list.Add(v.Entry.Path); }
        else list.RemoveAll(p => p.Equals(v.Entry.Path, StringComparison.OrdinalIgnoreCase));
        if (list.Count == 0) r.Shapes.Remove(sel.Path);
        UpdateVariantsText(sel);
        foreach (var e in Entries) e.RefreshRole(r);
    }

    private void UpdateVariantsText(ReviewEntry sel)
    {
        int n = Review?.Shapes.GetValueOrDefault(sel.Path)?.Count(p => Review.Entries.Any(e => e.Include && e.Path.Equals(p, StringComparison.OrdinalIgnoreCase))) ?? 0;
        VariantsText = n == 0 ? "Tick other models in this pack that are versions of this one (open/closed, damaged, other shapes). They become one library entry."
            : $"{n} variation(s) will be one library entry with {sel.Name}.";
    }

    [RelayCommand]
    private void SeparateVariation()
    {
        if (Review is not { } r || Selected?.Entry is not { } sel) return;
        foreach (var kv in r.Shapes.ToList())
        {
            kv.Value.RemoveAll(p => p.Equals(sel.Path, StringComparison.OrdinalIgnoreCase));
            if (kv.Value.Count == 0) r.Shapes.Remove(kv.Key);
        }
        foreach (var e in Entries) e.RefreshRole(r);
        BuildVariantPicks(Selected);
    }

    private async Task ShowPreview(ReviewEntryItem? item)
    {
        PreviewImage = null; PreviewText = null; IsModelPreview = false; _model = null; HasTextureChoices = false; PackageContents = null;
        StopSound(); IsAudioPreview = false; _soundFile = null; SoundFacts = null;
        if (item == null || Review is not { } r) return;
        var e = item.Entry;
        var ext = Path.GetExtension(e.Name);
        var temp = Path.Combine(_paths.TempDir, "import-preview");
        try
        {
            if (e.Kind is AssetKind.UnityPackage or AssetKind.Archive)
            {
                // What's inside (a .unitypackage, or a zip/rar/7z such as Synty's source files): the package is pulled
                // out to the scratch folder (if it's in a zip) and only read.
                var key = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes($"{r.SourcePath}|{e.Path}|{e.Size}")))[..16];
                var pc = new PackageContentsViewModel(() => Task.Run(() => r.IsLoose && LooseFiles.Map(r.SourcePath).TryGetValue(e.Path, out var real)
                        ? real : (string?)PackImporter.ExtractForPreview(r.SourcePath, e.Path, temp)),
                    Path.Combine(_paths.TempDir, "package-preview", key));
                PackageContents = pc;
                await pc.LoadAsync();
                return;
            }
            if (e.Size > 300_000_000) { PreviewText = "Too big to preview here."; return; }
            if (Classifier.IsPreviewableImage(ext))
            {
                var f = await Task.Run(() => PackImporter.ExtractForPreview(r.SourcePath, e.Path, temp));
                PreviewImage = await Task.Run(() => BitmapHelper.Load(f));
            }
            else if (Classifier.IsPreviewableModel(ext) || ext.Equals(".blend", StringComparison.OrdinalIgnoreCase))
            {
                PreviewModel m; List<(string Name, string Path)> options;
                if (ext.Equals(".blend", StringComparison.OrdinalIgnoreCase))
                {
                    // Blender exports the whole file as one FBX in the app's scratch folder; the .blend is only read.
                    var blender = AssetLibrarian.Core.Blender.BlendSplitter.FindBlender(_main.Settings.BlenderPath);
                    if (blender == null) { PreviewText = "Install Blender (free, blender.org) to preview .blend files, or set its path in ⚙ Settings."; return; }
                    PreviewText = "Asking Blender for a preview (a few seconds)...";
                    var key = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes($"{r.SourcePath}|{e.Path}|{e.Size}")))[..16];
                    var fbx = await Task.Run(async () =>
                    {
                        var f = PackImporter.ExtractForPreview(r.SourcePath, e.Path, temp);
                        return await AssetLibrarian.Core.Blender.BlendSplitter.PreviewAsync(blender, f, Path.Combine(_paths.TempDir, "blend-preview", key));
                    });
                    m = await Task.Run(() => ModelPreview.Load(fbx));
                    options = new();
                }
                else (m, options) = await Task.Run(() => LoadModel(r, e, temp, _cat, _paths));
                if (Selected != item) return;
                PreviewText = null;
                _model = m; _autoTextures = m.Meshes.Select(x => x.Texture).ToList(); _meshTextures = _autoTextures;
                _camera.Reset();
                _textureOptions = options;
                TextureChoices.Clear();
                if (options.Count > 1) { TextureChoices.Add(AutoTexture); foreach (var o in options) TextureChoices.Add(o.Name); }
                HasTextureChoices = TextureChoices.Count > 0;
                _previewTexture = HasTextureChoices ? AutoTexture : null; OnPropertyChanged(nameof(PreviewTexture));
                IsModelPreview = true;
                ApplyTextures();
            }
            else if (e.Kind == AssetKind.Audio)
            {
                var f = await Task.Run(() => PackImporter.ExtractForPreview(r.SourcePath, e.Path, temp));
                var (peaks, facts) = await Task.Run(() => AudioPlayer.Describe(f, 600));
                if (Selected != item) return;
                _soundFile = f;
                IsAudioPreview = true;
                if (peaks != null) PreviewImage = BitmapHelper.ToBitmap(Waveform.Render(peaks, 600, 160));
                SoundFacts = facts ?? "The app can't read this kind of sound file, so there's no waveform. Play may still work.";
            }
            else if (Classifier.IsText(ext) || e.Role is EntryRole.Licence or EntryRole.Link)
            {
                var bytes = await Task.Run(() => PackImporter.ReadEntry(r.SourcePath, e.Path));
                var text = System.Text.Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 20000));
                PreviewText = text;
            }
            else PreviewText = $"{e.Kind}, {item.SizeText}. No preview for this kind of file.";
        }
        catch (Exception ex) { PreviewText = "Preview failed: " + ex.Message; }
    }

    /// <summary>Set while a .unitypackage or archive is selected: its contents and previews.</summary>
    [ObservableProperty] private PackageContentsViewModel? _packageContents;

    /// <summary>Textured or plain grey: plain shows the shape clearly, textured shows what you'd get.</summary>
    [ObservableProperty] private bool _showTextures = true;
    [ObservableProperty] private bool _isModelPreview;
    public ObservableCollection<string> TextureChoices { get; } = new();
    [ObservableProperty] private string? _previewTexture;
    [ObservableProperty] private bool _hasTextureChoices;
    private const string AutoTexture = "As the model sets it";
    private PreviewModel? _model;
    private List<AssetLibrarian.Core.Preview.Pixels?>? _autoTextures, _meshTextures;
    private List<(string Name, string Path)> _textureOptions = new();
    private readonly ModelCamera _camera = new();

    partial void OnShowTexturesChanged(bool value) => ApplyTextures();

    partial void OnPreviewTextureChanged(string? value)
    {
        if (_model == null || value == null || Review is not { } r) return;
        if (value == AutoTexture) { _meshTextures = _autoTextures; ApplyTextures(); return; }
        var path = _textureOptions.FirstOrDefault(o => o.Name == value).Path;
        if (path == null) return;
        var model = _model;
        var temp = Path.Combine(_paths.TempDir, "import-preview");
        _ = Task.Run(() => BitmapHelper.LoadPixels(PackImporter.ExtractForPreview(r.SourcePath, path, temp))).ContinueWith(t =>
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (_model != model || t.IsFaulted) return;
                _meshTextures = model.Meshes.Select(_ => (AssetLibrarian.Core.Preview.Pixels?)t.Result).ToList();
                ApplyTextures();
            }));
    }

    private void ApplyTextures()
    {
        if (_model == null) return;
        for (int i = 0; i < _model.Meshes.Count; i++)
            _model.Meshes[i].Texture = ShowTextures && _meshTextures != null && i < _meshTextures.Count ? _meshTextures[i] : null;
        RenderModel();
    }

    private void RenderModel()
    {
        if (_model == null) return;
        PreviewImage = BitmapHelper.ToBitmap(ModelPreview.Render(_model, 420, 420, _camera.Yaw, _camera.Pitch, _camera.Zoom, 0xFF22262C, _camera.PanX, _camera.PanY));
    }

    bool IModelPreviewTarget.CanInteract => IsModelPreview && _model != null;
    public void RotateModel(double dx, double dy) { _camera.Rotate(dx, dy); RenderModel(); }
    public void PanModel(double dx, double dy) { _camera.Pan(dx, dy); RenderModel(); }
    public void ZoomModel(double delta) { _camera.ZoomBy(delta); RenderModel(); }
    public void ResetView() { _camera.Reset(); RenderModel(); }

    /// <summary>Loads the model with the textures its material names (or the best guess), and lists the pack's colour textures to swap to.</summary>
    private static (PreviewModel Model, List<(string Name, string Path)> Options) LoadModel(PackReview r, ReviewEntry e, string temp, Catalogue cat, LibraryPaths paths)
    {
        var f = PackImporter.ExtractForPreview(r.SourcePath, e.Path, temp);
        var folder = Path.GetDirectoryName(e.Path.Replace('\\', '/'))?.Replace('\\', '/') ?? "";
        // An OBJ names its materials in a .mtl next to it: extract those too, or the textures are lost.
        if (e.Name.EndsWith(".obj", StringComparison.OrdinalIgnoreCase))
            foreach (var mtl in r.Entries.Where(x => x.Name.EndsWith(".mtl", StringComparison.OrdinalIgnoreCase)
                                                     && (Path.GetDirectoryName(x.Path.Replace('\\', '/'))?.Replace('\\', '/') ?? "") == folder))
                PackImporter.ExtractForPreview(r.SourcePath, mtl.Path, temp);
        var m = ModelPreview.Load(f);
        var textures = r.Entries.Where(t => t.Kind == AssetKind.Texture && t.Role != EntryRole.Junk && Classifier.IsPreviewableImage(Path.GetExtension(t.Name))).ToList();
        var guess = TextureGuess.Pick(e.Path, textures.Select(t => t.Path));
        var cache = new Dictionary<string, AssetLibrarian.Core.Preview.Pixels?>(StringComparer.OrdinalIgnoreCase);
        AssetLibrarian.Core.Preview.Pixels? Load(string path)
        {
            if (cache.TryGetValue(path, out var px)) return px;
            try { px = BitmapHelper.LoadPixels(PackImporter.ExtractForPreview(r.SourcePath, path, temp)); } catch (Exception) { px = null; }
            return cache[path] = px;
        }
        // A Synty MaterialList in the pack says for sure which colour texture the model uses. If that texture isn't in
        // this pack (e.g. it's in POLYGON Generic), look for it in the library.
        Dictionary<string, List<string>>? map = null;
        var meshNames = m.Meshes.SelectMany(x => new[] { x.MeshName, x.NodeName }).ToList();
        foreach (var list in r.Entries.Where(x => MaterialList.IsMaterialList(x.Name)))
        {
            try { map = MaterialList.Parse(System.Text.Encoding.UTF8.GetString(PackImporter.ReadEntry(r.SourcePath, list.Path))); }
            catch (Exception) { continue; }
            if (MaterialList.Covers(map, e.Name, meshNames)) break;
            map = null;
        }
        var listedCache = new Dictionary<string, AssetLibrarian.Core.Preview.Pixels?>(StringComparer.OrdinalIgnoreCase);
        AssetLibrarian.Core.Preview.Pixels? Listed(string name)
        {
            if (listedCache.TryGetValue(name, out var px)) return px;
            if (textures.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } inPack) px = Load(inPack.Path);
            else if (cat.Assets.Where(t => t.Kind == AssetKind.Texture && t.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && !PackDetector.InQuarantine(t.Path))
                         .OrderBy(t => t.IsInContainer ? 1 : 0).FirstOrDefault() is { } inLibrary)
            {
                try { var lf = ContainerAccess.LocalFile(inLibrary, paths); px = lf == null ? null : BitmapHelper.LoadPixels(lf); } catch (Exception) { }
            }
            return listedCache[name] = px;
        }
        foreach (var mesh in m.Meshes)
        {
            // Each mesh can use a different texture, so the list is asked per mesh.
            if (map != null && MaterialList.TextureFor(map, e.Name, mesh.MeshName, mesh.NodeName) is { } ln && Listed(ln) is { } lpx) { mesh.Texture = lpx; continue; }
            // The texture the material names (if it's a colour texture), else the best guess from the pack.
            var named = mesh.TextureName == null ? null
                : textures.FirstOrDefault(t => t.Name.Equals(Path.GetFileName(mesh.TextureName), StringComparison.OrdinalIgnoreCase) && TextureGuess.LooksLikeColour(t.Name));
            var pick = named?.Path ?? guess;
            if (pick != null) mesh.Texture = Load(pick);
        }
        // Colour textures to swap between: the model's own folder first, then the rest of the pack (up to 40).
        var options = textures.Where(t => TextureGuess.LooksLikeColour(t.Name))
            .OrderBy(t => (Path.GetDirectoryName(t.Path.Replace('\\', '/'))?.Replace('\\', '/') ?? "") == folder ? 0 : 1)
            .ThenBy(t => t.Inner, StringComparer.OrdinalIgnoreCase).Take(40)
            .Select(t => (t.Inner, t.Path)).ToList();
        return (m, options);
    }

    [RelayCommand]
    private void TickAll() { foreach (var e in Entries.Where(e => e.Entry.Role != EntryRole.Link)) e.Include = true; }

    [RelayCommand]
    private void SkipPack()
    {
        _done.Add($"⏭ {Path.GetFileName(Review?.OriginalPath ?? Review?.SourcePath)}: skipped");
        Next();
    }

    [RelayCommand]
    private async Task ImportPack()
    {
        Refresh();
        if (Review is not { } r || r.Blocker != null) return;
        _busy = true; OnPropertyChanged(nameof(CanImport));
        ImportResult? res = null;
        await _main.RunBusy($"Importing {r.Name}", async ct =>
        {
            res = await Task.Run(() => PackImporter.Apply(r, _cat, _paths, DateTime.Now, null, ct), ct);
            await Task.Run(() => CatalogueStore.Save(_paths, _cat), ct);
        });
        _busy = false;
        if (res != null)
        {
            // Remember which name was chosen over the readme's other names, so the next pack by the same person matches.
            var learned = ReadmeScanner.AliasesFor(r.Readme, r.Vendor).ToList();
            if (learned.Count > 0)
            {
                foreach (var (alias, chosen) in learned) _main.Settings.AuthorAliases[alias] = chosen;
                try { _main.Settings.Save(); } catch (Exception) { }
            }
            _done.Add($"✔ {r.Name}: {res.Written} file(s) to {r.Destination}" + (res.Problems.Count > 0 ? $" ({res.Problems.Count} problem(s): {res.Problems[0]})" : ""));
            Next();
        }
        else { ResultText = _main.Status; OnPropertyChanged(nameof(CanImport)); }
    }

    [RelayCommand]
    private void Stop() => Finish();

    private void Finish()
    {
        try { var t = Path.Combine(_paths.TempDir, "import-preview"); if (Directory.Exists(t)) Directory.Delete(t, true); } catch (Exception) { } // our own preview copies only
        _main.AfterImportReview(_done);
        Close();
    }
}
