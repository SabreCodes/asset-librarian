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
public partial class ImportReviewViewModel : DialogBase
{
    private readonly MainViewModel _main;
    private int _index = -1;
    private readonly LibraryPaths _paths;
    private readonly Catalogue _cat;
    public PackReview? Review { get; private set; }
    private readonly List<string> _done = new();
    public IReadOnlyList<string> Done => _done;

    public ObservableCollection<ReviewEntryItem> Entries { get; } = new();
    public ObservableCollection<EntrySection> Sections { get; } = new();
    [ObservableProperty] private bool _showKeepArchive = true;
    [ObservableProperty] private string _discardSourceLabel = "Leave them out";
    [ObservableProperty] private string _keepArchiveHeading = "Original archive";
    public ObservableCollection<FormatButton> FormatButtons { get; } = new();
    [ObservableProperty] private string _formatText = "";

    internal void SelectFrom(EntrySection section, ReviewEntryItem item)
    {
        foreach (var s in Sections.Where(s => s != section)) s.ClearSelection();
        Selected = item;
    }

    public IReadOnlyList<string> EntrySortChoices { get; } = new[] { "Name A to Z", "Name Z to A", "Size (largest first)", "Folder", "Unticked first" };
    [ObservableProperty] private string _entrySort = "Name A to Z";
    partial void OnEntrySortChanged(string value) => BuildSections();

    private IEnumerable<ReviewEntryItem> SortEntries(IEnumerable<ReviewEntryItem> items)
    {
        var n = AssetLibrarian.Core.Preview.NaturalOrder.Instance;
        static string FileName(ReviewEntryItem i) => System.IO.Path.GetFileName(i.Inner.TrimEnd('/'));
        return EntrySort switch
        {
            "Name Z to A" => items.OrderByDescending(FileName, n),
            "Size (largest first)" => items.OrderByDescending(i => i.Entry.Size),
            "Folder" => items.OrderBy(i => i.Inner, n),
            "Unticked first" => items.OrderBy(i => i.Include).ThenBy(FileName, n),
            _ => items.OrderBy(FileName, n),
        };
    }

    private void BuildSections()
    {
        Sections.Clear();
        foreach (var g in Entries.GroupBy(e => FormatChoice.Section(e.Entry))
                     .OrderBy(g => Array.IndexOf(FormatChoice.SectionOrder, g.Key)))
            Sections.Add(new EntrySection(this, g.Key, SortEntries(g)));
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
        Review.OnlyFormat = ext;
        foreach (var e in Entries) e.Sync();
        Refresh();
    }
    public string[] Domains => PackDetector.Domains;
    /// <summary>The built-in licences, then the ones saved from web pages (Tools > Licences from a web page).</summary>
    public string[] LicenceChoices { get; }
    [ObservableProperty] private string? _savedLicenceWarning;

    [ObservableProperty] private string _header = "";
    /// <summary>"Replaces X" / "A copy of X" for a pack that was imported before, or null.</summary>
    [ObservableProperty] private string? _duplicateNote;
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
        foreach (var (label, load) in packs) Slots.Add(new PackSlot(label, load));
        HasSeveral = Slots.Count > 1;
        WatchSlots();
        _paths = main.Paths!;
        _cat = main.Catalogue!;
        LicenceChoices = LicenceStore.Templates.Select(t => t.Label)
            .Concat(SavedLicences.ImportChoices(_paths, SavedLicences.Load(_paths))).ToArray();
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

    /// <summary>Opens the next pack still waiting (after this one, then from the top), or finishes when none is left.</summary>
    private void Next()
    {
        int n = Slots.Count;
        for (int step = 1; step <= n; step++)
        {
            int i = ((_index < 0 ? -1 : _index) + step) % n;
            var slot = Slots[i];
            if (slot.State != SlotState.Waiting) continue;
            if (EnsureLoaded(slot)) { Show(i); return; }
        }
        Finish();
    }

    /// <summary>Reads a pack (once). A pack that can't be read is noted and left out.</summary>
    private bool EnsureLoaded(PackSlot slot)
    {
        if (slot.Review != null) return true;
        if (slot.State != SlotState.Waiting) return false;
        try { slot.Review = slot.Load(); slot.Review.SuggestedTags ??= slot.Review.Tags.ToList(); return true; }
        catch (Exception ex)
        {
            slot.State = SlotState.Failed;
            slot.Note = $"Couldn't read it ({ex.Message})";
            _done.Add($"⚠ {slot.Label}: couldn't read it ({ex.Message})");
            return false;
        }
        finally { slot.RefreshStatus(); }
    }

    /// <summary>Shows a pack on the review screen, with the choices already made for it (here or copied from another pack).</summary>
    private void Show(int index)
    {
        ClosePreview();
        Entries.Clear();
        _index = index;
        Review = Slots[index].Review;
        var r = Review!;
        foreach (var s in Slots) s.IsCurrent = s == Slots[index];
        var label = r.IsLoose ? $"{r.Entries.Count} picked file(s)" + (r.ExistingPackId != null ? $", added to {r.Name}" : "") : Path.GetFileName(r.OriginalPath ?? r.SourcePath);
        Header = $"Pack {_index + 1} of {Slots.Count}:  {label}  ({CatalogueExporter.Bytes(r.SourceBytes)})"
                 + (r.Groups.Count > 0 ? $"  ·  {r.Groups.Count} model(s) from the grouping screen" : "");
        DuplicateNote = r.DuplicateNote;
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
        _buildNotes = r.LicenceNotes ?? ""; _buildConfirmed = r.CopiedLicence == null && r.LicenceConfirmed;
        _copiedConfirmed = r.CopiedLicence != null && r.LicenceConfirmed;
        OnPropertyChanged(nameof(CopiedConfirmed));
        ShowCopiedLicence(r);
        OnPropertyChanged(nameof(BuildLabel)); OnPropertyChanged(nameof(BuildNotes)); OnPropertyChanged(nameof(BuildConfirmed));

        AskSource = r.HasSource;
        DiscardSourceLabel = r.HasUnityPackage ? "Leave them out (the Unity package is enough)" : "Leave them out";
        _keepSource = r.Source == SourceChoice.KeepInSourceFolder; _discardSource = r.Source == SourceChoice.Discard;
        OnPropertyChanged(nameof(KeepSource)); OnPropertyChanged(nameof(DiscardSource));
        var src = r.Entries.Where(e => e.Role == EntryRole.Source).ToList();
        SourceText = r.HasUnityPackage
            ? $"This pack has a Unity package and {src.Count} source file(s) ({CatalogueExporter.Bytes(src.Sum(e => e.Size))}), e.g. FBX and textures for editing in Blender."
            : $"This pack has {src.Count} source file(s) ({CatalogueExporter.Bytes(src.Sum(e => e.Size))}): {SourceExamples(src)}. Kept, they go in the pack's _Source folder and are listed on the Source page.";

        _keepArchive = r.KeepArchive; OnPropertyChanged(nameof(KeepArchive));
        LicencePickedText = r.LicenceFromFile != null ? $"Using {Path.GetFileName(r.LicenceFromFile)} ({r.Licence})" : "";
        if (r.IsLoose)
        {
            var inLib = AssetLibrarian.Core.Import.LooseFiles.Map(r.SourcePath).Values.Count(f => PathSafety.IsInside(f, _paths.Root));
            ShowKeepArchive = inLib > 0;
            KeepArchiveHeading = "Original files";
            KeepArchiveText = $"Keep the {inLib} original file(s) where they are too. Unticked, they move to _ToDelete once copied into the pack (Put back restores them).";
            Refresh();
            ShowPackIcon();
            return;
        }
        ShowKeepArchive = true; KeepArchiveHeading = "Original archive";
        bool inside = PathSafety.IsInside(r.OriginalPath ?? r.SourcePath, _paths.Root);
        var what = r.OriginalPath != null ? "file" : "archive";
        if (r.OriginalIsSource)
        {
            // A .blend: kept as the pack's source file, so it's on the Source page with the same pack and licence.
            var name = Path.GetFileName(r.OriginalPath);
            KeepArchiveHeading = "Original .blend (source file)";
            KeepArchiveText = (inside ? $"Keep {name} as this pack's source file: it moves into the pack's _Source folder and is listed on the Source page. Unticked, it moves to _ToDelete, where you can still get it back."
                                      : $"Keep a copy of {name} as this pack's source file, in the pack's _Source folder (needs {CatalogueExporter.Bytes(r.SourceBytes)} more), listed on the Source page. Unticked, the original stays where it is.");
        }
        else KeepArchiveText = inside
            ? $"Keep the original {what} in _Archives (uses {CatalogueExporter.Bytes(r.SourceBytes)}). Unticked, it moves to _ToDelete, where you can still get it back."
            : $"Keep a copy of the original {what} in _Archives (needs {CatalogueExporter.Bytes(r.SourceBytes)} more). Unticked, the original stays where it is.";
        Refresh();
        ShowPackIcon();
    }

    private static string SourceExamples(List<ReviewEntry> src)
    {
        var names = src.Select(e => e.Inner.Split('/') is { Length: > 1 } segs && SourceFiles.IsSourceFolderName(segs[0]) ? segs[0] + "/" : e.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(3).ToList();
        return string.Join(", ", names) + (src.Count > names.Count && names.Count == 3 ? "..." : "");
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
        SavedLicenceWarning = null;
        if (tpl == null && SavedLicences.ByName(BuildLabel) is { } saved)
        {
            var copy = SavedLicences.Present(_paths, saved).LastOrDefault();
            BuildSummary = $"Saved from a web page" + (copy != null ? $" on {copy.SavedOn:d MMM yyyy}. The pack will point at that copy in _Licenses." : ".")
                + " The terms that apply are the ones on the page below.";
            BuildUrl = Uri.TryCreate(saved.Url, UriKind.Absolute, out var su) ? su : null;
            SavedLicenceWarning = saved.Warning;
        }
        r.Tags = Tags.Parse(TagsText);
        r.KeepArchive = KeepArchive;
        r.Source = !AskSource ? SourceChoice.NotAsked : KeepSource ? SourceChoice.KeepInSourceFolder : DiscardSource ? SourceChoice.Discard : SourceChoice.NotAsked;
        bool fileTicked = r.LicenceEntry != null && r.Entries.Any(e => e.Path == r.LicenceEntry && e.Include);
        if (!fileTicked && r.LicenceFromFile == null && r.CopiedLicence != null)
            r.LicenceConfirmed = CopiedConfirmed;
        else if (!fileTicked && r.LicenceFromFile == null && BuildLabel != null)
        {
            r.Licence = BuildLabel;
            r.LicenceConfirmed = BuildConfirmed;
            r.LicenceNotes = BuildNotes;
        }
        else r.LicenceConfirmed = false;
        LicenceSummary = fileTicked ? $"✔ Licence: {r.Licence} (from {Path.GetFileName(r.LicenceEntry)}), saved once in _Licenses"
            : r.LicenceFromFile != null ? $"✔ Licence: {Path.GetFileName(r.LicenceFromFile)} from your PC, copied into _Licenses"
            : r.CopiedLicence != null ? (r.LicenceConfirmed ? $"✔ Licence: {r.CopiedLicenceName} copied from {r.LicenceCopiedFrom}, saved once in _Licenses"
                                                          : $"✖ Licence copied from {r.LicenceCopiedFrom}: tick to confirm it applies to this pack too")
            : r.LicenceConfirmed && SavedLicences.ByName(r.Licence) != null ? $"✔ Licence: {r.Licence}, your saved copy in _Licenses"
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
        if (_index >= 0 && _index < Slots.Count) Slots[_index].RefreshStatus();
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
    partial void OnBuildLabelChanged(string? value)
    {
        // Choosing a licence here replaces one copied from another pack.
        if (Review is { CopiedLicence: not null } r && value != null) { r.CopiedLicence = null; r.CopiedLicenceName = null; ShowCopiedLicence(r); }
        if (Review is { } r2 && value != r2.Licence) r2.LicenceCopiedFrom = null;
        Refresh();
    }
    partial void OnCopiedConfirmedChanged(bool value) => Refresh();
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

    /// <summary>
    /// Closes whatever the preview shows (model, picture, sound, a package's listing) and clears the file pick, so the
    /// next pack starts clean.
    /// </summary>
    private void ClosePreview()
    {
        _previewVersion++;
        foreach (var s in Sections) s.ClearSelection();
        _selected = null; OnPropertyChanged(nameof(Selected));
        ResetPreview();
        BuildVariantPicks(null);
    }

    private void ResetPreview()
    {
        PreviewImage = null; PreviewText = null; IsModelPreview = false; Viewer.Clear();
        PackageContents?.StopSound(); PackageContents = null;
        StopSound(); IsAudioPreview = false; _soundFile = null; SoundFacts = null;
    }

    private int _previewVersion;

    /// <summary>Opens the pack's icon or preview picture, if it has one, when the pack opens.</summary>
    private void ShowPackIcon()
    {
        var icon = PackIcon.Find(Entries.Select(e => e.Entry));
        var item = icon == null ? null : Entries.FirstOrDefault(e => e.Entry == icon);
        var section = item == null ? null : Sections.FirstOrDefault(s => s.Items.Contains(item));
        if (item == null || section == null) return;
        section.IsExpanded = true;
        section.Selected = item; // shows it, like a click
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
        ResetPreview();
        int version = ++_previewVersion;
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
                var bmp = await Task.Run(() => BitmapHelper.Load(f));
                if (version != _previewVersion) return;
                PreviewImage = bmp;
            }
            else if (Classifier.IsPreviewableModel(ext) || ext.Equals(".blend", StringComparison.OrdinalIgnoreCase))
            {
                PreviewModel m; List<TextureOption> options;
                if (ext.Equals(".blend", StringComparison.OrdinalIgnoreCase))
                {
                    // Blender exports the whole file as one FBX in the app's scratch folder; the .blend is only read.
                    var blender = AssetLibrarian.Core.Blender.BlendSplitter.FindBlender(_main.Settings.BlenderPath);
                    if (blender == null) { PreviewText = "Install Blender (free, blender.org) to preview .blend files, or set its path in ⚙ Settings."; return; }
                    PreviewText = "Asking Blender for a preview (a few seconds)...";
                    var key = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes($"{r.SourcePath}|{e.Path}|{e.Size}|colours2")))[..16];
                    var fbx = await Task.Run(async () =>
                    {
                        var f = PackImporter.ExtractForPreview(r.SourcePath, e.Path, temp);
                        return await AssetLibrarian.Core.Blender.BlendSplitter.PreviewAsync(blender, f, Path.Combine(_paths.TempDir, "blend-preview", key));
                    });
                    m = await Task.Run(() => ModelPreview.Load(fbx));
                    options = new();
                }
                else (m, options) = await Task.Run(() => LoadModel(r, e, temp, _cat, _paths));
                if (Selected != item || version != _previewVersion) return;
                PreviewText = null;
                Viewer.Show(m, options);
                IsModelPreview = true;
            }
            else if (e.Kind == AssetKind.Audio)
            {
                var f = await Task.Run(() => PackImporter.ExtractForPreview(r.SourcePath, e.Path, temp));
                var (peaks, facts) = await Task.Run(() => AudioPlayer.Describe(f, 600));
                if (Selected != item || version != _previewVersion) return;
                _soundFile = f;
                IsAudioPreview = true;
                if (peaks != null) PreviewImage = BitmapHelper.ToBitmap(Waveform.Render(peaks, 600, 160));
                SoundFacts = facts ?? "The app can't read this kind of sound file, so there's no waveform. Play may still work.";
            }
            else if (Classifier.IsText(ext) || e.Role is EntryRole.Licence or EntryRole.Link)
            {
                var bytes = await Task.Run(() => PackImporter.ReadEntry(r.SourcePath, e.Path));
                var text = System.Text.Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 20000));
                if (version != _previewVersion) return;
                PreviewText = text;
            }
            else PreviewText = $"{e.Kind}, {item.SizeText}. No preview for this kind of file.";
        }
        catch (Exception ex) { PreviewText = "Preview failed: " + ex.Message; }
    }

    /// <summary>Set while a .unitypackage or archive is selected: its contents and previews.</summary>
    [ObservableProperty] private PackageContentsViewModel? _packageContents;

    /// <summary>The 3D preview, the same one the Library and package listings use.</summary>
    public ModelViewer Viewer { get; } = new();
    [ObservableProperty] private bool _isModelPreview;

    /// <summary>Loads the model with the textures its material names (or the best guess), and lists the pack's colour textures to swap to.</summary>
    private static (PreviewModel Model, List<TextureOption> Options) LoadModel(PackReview r, ReviewEntry e, string temp, Catalogue cat, LibraryPaths paths)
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
            lock (cache) // also called later, off the UI thread, when another texture is picked
            {
                if (cache.TryGetValue(path, out var px)) return px;
                try { px = BitmapHelper.LoadPixels(PackImporter.ExtractForPreview(r.SourcePath, path, temp)); } catch (Exception) { px = null; }
                return cache[path] = px;
            }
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
            if (map != null && MaterialList.TextureFor(map, e.Name, mesh.MeshName, mesh.NodeName) is { } ln && Listed(ln) is { } lpx) { mesh.Texture = lpx; mesh.TextureFile = ln; continue; }
            // The texture the material names (if it's a colour texture), else the best guess from the pack.
            var named = mesh.TextureName == null ? null
                : textures.FirstOrDefault(t => t.Name.Equals(Path.GetFileName(mesh.TextureName), StringComparison.OrdinalIgnoreCase) && TextureGuess.LooksLikeColour(t.Name));
            var pick = named?.Path ?? (mesh.HasOwnColour ? null : guess); // its own colour beats a guess
            if (pick != null && Load(pick) is { } px) { mesh.Texture = px; mesh.TextureFile = Path.GetFileName(pick.Replace('\\', '/')); }
        }
        // A model shown in its own material colours gets no texture picker: a colour palette on it only looks wrong.
        if (TextureVariants.PlainColourOnly(m)) return (m, new());
        var colour = textures.Where(t => TextureGuess.LooksLikeColour(t.Name) && !PackIcon.IsPicture(t.Name)).ToList();
        var used = m.Meshes.Select(x => x.TextureFile).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // Only real variations of the texture it uses (Texture_01_A, _01_B...); with none found, the pack's colour
        // textures to try, the model's own folder first (up to 40).
        var picks = used.Count > 0
            ? TextureVariants.Of(used, colour, t => t.Name)
            : colour.OrderBy(t => (Path.GetDirectoryName(t.Path.Replace('\\', '/'))?.Replace('\\', '/') ?? "") == folder ? 0 : 1)
                .ThenBy(t => t.Inner, StringComparer.OrdinalIgnoreCase).Take(40).ToList();
        var options = picks.Select(t => new TextureOption(t.Inner, () => Load(t.Path))).ToList();
        // A listed texture that lives in another pack of the library (e.g. POLYGON Generic): its variations are there too.
        foreach (var name in used.Where(u => !colour.Any(t => t.Name.Equals(u, StringComparison.OrdinalIgnoreCase))))
        {
            var home = cat.Assets.Where(t => t.Kind == AssetKind.Texture && t.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && !PackDetector.InQuarantine(t.Path))
                .OrderBy(t => t.IsInContainer ? 1 : 0).FirstOrDefault();
            if (home == null) continue;
            var siblings = cat.Assets.Where(t => t.Kind == AssetKind.Texture && t.PackKey == home.PackKey && !PackDetector.InQuarantine(t.Path)
                                                 && Classifier.IsPreviewableImage(t.Extension)
                                                 && (home.IsInContainer ? t.IsInContainer && t.Path == home.Path : !t.IsInContainer));
            foreach (var t in TextureVariants.Of(new[] { name }, siblings, t => t.Name))
                if (!options.Any(o => o.Name.Equals(t.Name, StringComparison.OrdinalIgnoreCase)))
                    options.Add(new TextureOption(t.Name, () =>
                    {
                        try { var lf = ContainerAccess.LocalFile(t, paths); return lf == null ? null : BitmapHelper.LoadPixels(lf); }
                        catch (Exception) { return null; }
                    }));
        }
        return (m, options);
    }

    [RelayCommand]
    private void TickAll() { foreach (var e in Entries.Where(e => e.Entry.Role != EntryRole.Link)) e.Include = true; }

    [RelayCommand]
    private void SkipPack()
    {
        _done.Add($"⏭ {Path.GetFileName(Review?.OriginalPath ?? Review?.SourcePath)}: skipped");
        if (_index >= 0) { Slots[_index].State = SlotState.Skipped; Slots[_index].RefreshStatus(); }
        Next();
    }

    [RelayCommand]
    private async Task ImportPack()
    {
        Refresh();
        if (Review is not { } r || r.Blocker != null || _index < 0) return;
        _busy = true; OnPropertyChanged(nameof(CanImport));
        var ok = await ImportOne(Slots[_index]);
        _busy = false;
        if (ok) Next();
        else { ResultText = _main.Status; OnPropertyChanged(nameof(CanImport)); }
    }

    /// <summary>Imports one reviewed pack. Returns false (and notes why) if it failed; nothing else is touched.</summary>
    private async Task<bool> ImportOne(PackSlot slot)
    {
        if (slot.Review is not { } r || r.Blocker != null) return false;
        ImportResult? res = null;
        await _main.RunBusy($"Importing {r.Name}", async ct =>
        {
            res = await Task.Run(() => PackImporter.Apply(r, _cat, _paths, DateTime.Now, null, ct), ct);
            await Task.Run(() => CatalogueStore.Save(_paths, _cat), ct);
        });
        if (res != null)
        {
            // Remember which name was chosen over the readme's other names, so the next pack by the same person matches.
            var learned = ReadmeScanner.AliasesFor(r.Readme, r.Vendor).ToList();
            if (learned.Count > 0)
            {
                foreach (var (alias, chosen) in learned) _main.Settings.AuthorAliases[alias] = chosen;
                try { _main.Settings.Save(); } catch (Exception) { }
            }
            _done.Add($"✔ {r.Name}: {res.Written} file(s) to {r.Destination}" + (res.Replaced > 0 ? $" (the old pack's {res.Replaced} file(s) moved to _ToDelete)" : "") + (res.Problems.Count > 0 ? $" ({res.Problems.Count} problem(s): {res.Problems[0]})" : ""));
            slot.State = SlotState.Imported;
            slot.Note = $"{res.Written} file(s) imported";
            slot.RefreshStatus();
            return true;
        }
        slot.Note = _main.Status;
        slot.RefreshStatus();
        return false;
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
