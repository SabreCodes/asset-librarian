using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetLibrarian.Core.Export;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using AssetLibrarian.Core.Scanning;

namespace AssetLibrarian.App.ViewModels;

/// <summary>One pack in the pack browser grid.</summary>
public sealed partial class PackCard : ObservableObject
{
    public PackCard(PackInfo info, LibraryView view, AssetItem? cover, string counts)
    {
        Info = info; View = view; Cover = cover; Counts = counts;
    }
    public PackInfo Info { get; }
    public LibraryView View { get; }
    /// <summary>The picture on the card: the pack's own icon/preview image if it has one, else its first model.</summary>
    public AssetItem? Cover { get; }
    public string Name => Info.Name;
    public string Vendor => Info.Vendor + (string.IsNullOrWhiteSpace(Info.Origin) ? "" : " · from " + Info.Origin) + (View.ShowName ? " · " + View.Entry.Name : "");
    public string Counts { get; }
    public bool NeedsLicence => string.IsNullOrWhiteSpace(Info.Licence) || Info.Licence == "Unknown";
    public string LicenceText => NeedsLicence ? "⚠ No licence" : "📜 " + Info.Licence;
    public string Size => CatalogueExporter.Bytes(Info.TotalBytes);
    public System.Windows.Input.ICommand? DeleteCommand { get; init; }
    public System.Windows.Input.ICommand? OpenCommand { get; init; }
    public string Glyph => Info.Domain switch { "3D" => "🧊", "Audio" => "🔊", "VFX" => "✨", "2D" => "🖼", _ => "📦" };
    /// <summary>Picked with Ctrl+click or Shift+click, for opening or sending several packs at once.</summary>
    [ObservableProperty] private bool _isSelected;
    /// <summary>Library and pack key: stays the same when the cards are made again.</summary>
    public string SelectionKey => View.Paths.Root + "|" + Info.Key;
}

/// <summary>The Packs page: every pack as a card; clicking one shows its assets in Library.</summary>
public partial class MainViewModel
{
    public ObservableCollection<PackCard> PackCards { get; } = new();
    public static IReadOnlyList<string> PackDomains { get; } = new[] { "All areas", "3D", "Audio", "VFX", "2D", "Mixed" };
    [ObservableProperty] private string _packSearch = "";
    [ObservableProperty] private string _packDomain = "All areas";
    [ObservableProperty] private bool _packsNeedingLicenceOnly;
    [ObservableProperty] private string _packBrowserSummary = "";
    public IReadOnlyList<string> PackSortChoices { get; } = new[] { "Name A to Z", "Name Z to A", "Vendor", "Size (largest first)", "Needs a licence first", "Area" };
    [ObservableProperty] private string _packSort = "Name A to Z";
    partial void OnPackSortChanged(string value) => RefreshPackCards();

    private IEnumerable<PackInfo> SortPacks(IEnumerable<PackInfo> packs)
    {
        var name = AssetLibrarian.Core.Preview.NaturalOrder.Instance;
        static bool Unlicensed(PackInfo p) => string.IsNullOrWhiteSpace(p.Licence) || p.Licence == "Unknown";
        return PackSort switch
        {
            "Name Z to A" => packs.OrderByDescending(p => p.Name, name),
            "Vendor" => packs.OrderBy(p => p.Vendor, name).ThenBy(p => p.Name, name),
            "Size (largest first)" => packs.OrderByDescending(p => p.TotalBytes),
            "Needs a licence first" => packs.OrderByDescending(Unlicensed).ThenBy(p => p.Name, name),
            "Area" => packs.OrderBy(p => p.Domain).ThenBy(p => p.Name, name),
            _ => packs.OrderBy(p => p.Name, name),
        };
    }

    partial void OnPackSearchChanged(string value) => RefreshPackCards();
    partial void OnPackDomainChanged(string value) => RefreshPackCards();
    partial void OnPacksNeedingLicenceOnlyChanged(bool value) => RefreshPackCards();

    private static readonly string[] CoverWords = { "icon", "preview", "cover", "thumbnail", "thumb", "screenshot", "promo", "banner" };

    private static AssetRecord? PickCover(List<AssetRecord> files, LibraryView v)
    {
        var loose = files.Where(a => !a.IsInContainer).ToList();
        var img = loose.Where(a => Classifier.IsPreviewableImage(a.Extension)).ToList();
        return img.FirstOrDefault(a => CoverWords.Any(w => Path.GetFileNameWithoutExtension(a.Name).Contains(w, StringComparison.OrdinalIgnoreCase)))
               ?? loose.Where(a => a.Kind == AssetKind.Model && Classifier.IsPreviewableModel(a.Extension))
                       .OrderByDescending(a => v.Groups?.GroupFor(a.Id) != null).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault()
               ?? img.FirstOrDefault(a => a.Kind == AssetKind.Texture && v.Groups?.IsRelatedOnly(a.Id) != true)
               ?? img.FirstOrDefault();
    }

    private static string CountsFor(List<AssetRecord> files)
    {
        static string Plural(int n, string one) => $"{n:N0} {one}{(n == 1 ? "" : "s")}";
        var parts = new List<string>();
        void Add(AssetKind k, string word) { var n = files.Count(a => a.Kind == k); if (n > 0) parts.Add(Plural(n, word)); }
        Add(AssetKind.Model, "model"); Add(AssetKind.Prefab, "prefab"); Add(AssetKind.Texture, "texture");
        Add(AssetKind.Audio, "sound"); Add(AssetKind.Animation, "animation"); Add(AssetKind.UnityPackage, "Unity package");
        return parts.Count == 0 ? Plural(files.Count, "file") : string.Join(" · ", parts.Take(4));
    }

    internal void RefreshPackCards()
    {
        PackCards.Clear();
        int total = 0, unlicensed = 0;
        foreach (var v in _views.Where(v => v.Catalogue != null))
        {
            var byPack = v.Catalogue!.Assets.GroupBy(a => a.PackKey, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            foreach (var p in SortPacks(v.Catalogue.Packs.Where(p => !PackDetector.InQuarantine(p.Key))))
            {
                total++;
                var files = byPack.GetValueOrDefault(p.Key) ?? new List<AssetRecord>();
                var cover = PickCover(files, v);
                PackCard card = null!;
                card = new PackCard(p, v, cover == null ? null : new AssetItem(cover, p, v), CountsFor(files))
                {
                    DeleteCommand = new RelayCommand(() => AskDeletePack(card)),
                    OpenCommand = new RelayCommand(() => OpenPack(card)),
                };
                if (card.NeedsLicence) unlicensed++;
                if (PackDomain != "All areas" && !p.Domain.Equals(PackDomain, StringComparison.OrdinalIgnoreCase)) continue;
                if (PacksNeedingLicenceOnly && !card.NeedsLicence) continue;
                if (PackSearch.Length > 0 && !PackSearch.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                        .All(w => (p.Name + " " + p.Vendor + " " + p.Licence + " " + p.Origin).Contains(w, StringComparison.OrdinalIgnoreCase))) continue;
                card.IsSelected = _pickedPacks.Contains(card.SelectionKey);
                PackCards.Add(card);
            }
        }
        if (_views.Count(v => v.Catalogue != null) > 1)
        {
            // Several libraries: one list in the chosen order, not one library after another.
            var order = SortPacks(PackCards.Select(c => c.Info)).ToList();
            var sorted = PackCards.OrderBy(c => order.IndexOf(c.Info)).ToList();
            PackCards.Clear(); foreach (var c in sorted) PackCards.Add(c);
        }
        PackBrowserSummary = total == 0 ? "No packs yet. Import some, or scan your library."
            : $"{PackCards.Count:N0} of {total:N0} packs" + (unlicensed > 0 ? $" · {unlicensed:N0} still need a licence" : " · every pack has a licence");
        // Picks that are now hidden by the search stay picked but don't count: what you see is what you act on.
        OnPickedPacksChanged();
    }

    // ---------- Picking several packs (Ctrl+click, Shift+click) ----------

    /// <summary>Picked packs by <see cref="PackCard.SelectionKey"/>, kept when the cards are made again (search, sort).</summary>
    private readonly HashSet<string> _pickedPacks = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Where a Shift+click range starts: the last card clicked with Ctrl or Shift.</summary>
    private string? _pickAnchor;

    public List<PackCard> PickedPackCards => PackCards.Where(c => c.IsSelected).ToList();
    public int PickedPackCount => PackCards.Count(c => c.IsSelected);
    public bool HasPickedPacks => PickedPackCount > 0;
    public string PickedPacksText => PickedPackCount == 1 ? "1 pack selected" : $"{PickedPackCount:N0} packs selected";

    private void OnPickedPacksChanged()
    {
        OnPropertyChanged(nameof(PickedPackCount)); OnPropertyChanged(nameof(HasPickedPacks)); OnPropertyChanged(nameof(PickedPacksText));
    }

    /// <summary>Ctrl+click: adds the card to the picked packs, or takes it out.</summary>
    public void TogglePick(PackCard card)
    {
        card.IsSelected = !card.IsSelected;
        if (card.IsSelected) _pickedPacks.Add(card.SelectionKey); else _pickedPacks.Remove(card.SelectionKey);
        _pickAnchor = card.SelectionKey;
        OnPickedPacksChanged();
    }

    /// <summary>Shift+click: picks every card from the last one clicked to this one (as shown, in the current order).</summary>
    public void PickRange(PackCard card)
    {
        var to = PackCards.IndexOf(card);
        var from = _pickAnchor == null ? -1 : PackCards.ToList().FindIndex(c => c.SelectionKey.Equals(_pickAnchor, StringComparison.OrdinalIgnoreCase));
        if (from < 0) from = to;
        for (int i = Math.Min(from, to); i <= Math.Max(from, to); i++)
        {
            PackCards[i].IsSelected = true;
            _pickedPacks.Add(PackCards[i].SelectionKey);
        }
        _pickAnchor ??= card.SelectionKey;
        OnPickedPacksChanged();
    }

    [RelayCommand]
    public void ClearPackPicks()
    {
        foreach (var c in PackCards) c.IsSelected = false;
        _pickedPacks.Clear();
        _pickAnchor = null;
        OnPickedPacksChanged();
    }

    [RelayCommand] private void OpenPickedPacks() => OpenPacks(PickedPackCards);
    [RelayCommand] private void DeletePickedPacks() => AskDeletePacks(PickedPackCards);

    // ---------- Several packs open in Library ----------

    /// <summary>Packs shown together in Library (library root + "|" + pack key), or null for the usual one pack or all.</summary>
    private HashSet<string>? _openPacks;
    [ObservableProperty] private string _openPacksText = "";
    public bool HasOpenPacks => _openPacks != null;
    public string PackButtonLabel => _openPacks != null ? $"{_openPacks.Count} packs" : SelectedPack?.Label ?? "All packs";

    /// <summary>Opens several packs at once: Library lists all their files together. One pack opens the usual way.</summary>
    public void OpenPacks(IReadOnlyList<PackCard> cards)
    {
        if (cards.Count == 0) return;
        if (cards.Count == 1) { OpenPack(cards[0]); return; }
        if (!string.IsNullOrEmpty(PackFilter)) PackFilter = "";
        SearchText = "";
        // Library, unless none of them has any library files (only source files): then the Source page.
        var source = cards.All(c => !c.View.PacksWithLibraryFiles.Contains(c.Info.Key) && c.View.PacksWithSource.Contains(c.Info.Key));
        _openPacks = cards.Select(c => c.SelectionKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        OpenPacksText = "Showing " + string.Join(", ", cards.Select(c => c.Info.Name).Take(6)) + (cards.Count > 6 ? $" and {cards.Count - 6} more" : "");
        _refreshingPacks = true;
        try { SelectedPack = Packs.FirstOrDefault(); }
        finally { _refreshingPacks = false; }
        if (SourceMode != source) SourceMode = source; // rebuilds the list
        OnOpenPacksChanged();
        ApplyFilter();
        Ui?.Navigate(source ? "source" : "library");
    }

    [RelayCommand]
    public void CloseOpenPacks()
    {
        if (_openPacks == null) return;
        _openPacks = null;
        OpenPacksText = "";
        OnOpenPacksChanged();
        ApplyFilter();
    }

    /// <summary>Another library (or all of them) is being shown: packs opened together belong to the old one, so drop them
    /// (otherwise the list would stay empty). Also drops picks on the Packs page for the same reason.</summary>
    private void ResetOpenPacks()
    {
        if (_openPacks != null) { _openPacks = null; OpenPacksText = ""; OnOpenPacksChanged(); }
        _pickedPacks.Clear(); _pickAnchor = null;
    }

    private void OnOpenPacksChanged() { _temporaryPackChoice.Clear(); OnPropertyChanged(nameof(HasOpenPacks)); OnPropertyChanged(nameof(PackButtonLabel)); }

    /// <summary>
    /// Opens a pack: Library shows just its assets, or the Source page when all it has is source files (a .blend, a
    /// SourceFiles zip). Its first model (or cover) is picked, so the preview shows this pack and not the last file you looked at.
    /// </summary>
    [RelayCommand]
    private void OpenPack(PackCard? card)
    {
        if (card == null) return;
        if (_openPacks != null) { _openPacks = null; OpenPacksText = ""; OnOpenPacksChanged(); }
        var key = card.Info.Key;
        var page = card.View.PacksWithLibraryFiles.Contains(key) || !card.View.PacksWithSource.Contains(key) ? "library" : "source";
        if (!string.IsNullOrEmpty(PackFilter)) PackFilter = "";
        SearchText = "";
        if (SourceMode != (page == "source")) SourceMode = page == "source";
        var item = Packs.FirstOrDefault(p => p.Info?.Key == key && p.View == card.View);
        if (item == null) { RefreshPacks(); item = Packs.FirstOrDefault(p => p.Info?.Key == key && p.View == card.View); }
        if (item != null) SelectedPack = item;
        Ui?.Navigate(page);
        var first = FirstToPreview(card);
        if (first != null) Ui?.SelectAssets(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { first.Record.Id }, revealMissing: false);
    }

    /// <summary>What to show first when a pack is opened: its first model or .blend, else its cover if listed, else its first file.</summary>
    private AssetItem? FirstToPreview(PackCard card)
    {
        var listed = Assets.Where(a => a.View == card.View).ToList();
        return listed.Where(a => a.Record.Kind is AssetKind.Model or AssetKind.SourceArt && !a.Record.IsInContainer)
                     .OrderBy(a => a.Record.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault()
               ?? listed.FirstOrDefault(a => card.Cover != null && a.Record.Id.Equals(card.Cover.Record.Id, StringComparison.OrdinalIgnoreCase))
               ?? listed.FirstOrDefault();
    }
}
