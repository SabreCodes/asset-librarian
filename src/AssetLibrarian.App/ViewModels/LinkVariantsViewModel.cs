using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using AssetLibrarian.Core.Scanning;

namespace AssetLibrarian.App.ViewModels;

/// <summary>One model you can tick as a variation (and, among the ones you picked, choose as the base).</summary>
public partial class VariantChoice : ObservableObject
{
    private readonly Action _changed;
    public VariantChoice(AssetRecord a, string why, Action changed, bool ticked = false)
    {
        Asset = a; Why = why; _changed = changed; _ticked = ticked;
    }
    public AssetRecord Asset { get; }
    public string Name => Asset.Name;
    public string Why { get; }
    public string Where => System.IO.Path.GetDirectoryName(Asset.InnerPath ?? Asset.Path)?.Replace('\\', '/') ?? "";
    [ObservableProperty] private bool _ticked;
    [ObservableProperty] private bool _isBase;
    partial void OnTickedChanged(bool value) => _changed();
    partial void OnIsBaseChanged(bool value) { if (value) _changed(); }
}

/// <summary>
/// "Link other variations": makes other models versions of this one (one library entry with a variation picker).
/// Shows smart suggestions (same pack, same folder, similar names) and a searchable list of every model.
/// When several models were selected, you pick which one is the base and what the entry is called.
/// </summary>
public partial class LinkVariantsViewModel : DialogBase
{
    private readonly MainViewModel _main;
    private readonly LibraryView _view;
    private readonly List<AssetRecord> _pool;
    private readonly Dictionary<string, VariantChoice> _all = new(StringComparer.OrdinalIgnoreCase);

    public LinkVariantsViewModel(MainViewModel main, LibraryView view, AssetRecord current, IReadOnlyList<AssetRecord> selected)
    {
        _main = main; _view = view;
        var cat = view.Catalogue!;
        var groups = view.Groups!;
        var linked = (groups.GroupFor(current.Id)?.Shapes ?? new()).Select(s => s.AssetId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _pool = cat.Assets.Where(a => GroupIndex.IsBase(a) && !groups.IsRelatedOnly(a.Id) && !linked.Contains(a.Id) && !PackDetector.InQuarantine(a.Path)
                                     && !a.Id.Equals(current.Id, StringComparison.OrdinalIgnoreCase)).ToList();

        var picked = new List<AssetRecord> { current };
        picked.AddRange(selected.Where(s => !s.Id.Equals(current.Id, StringComparison.OrdinalIgnoreCase) && GroupIndex.IsBase(s)));
        foreach (var a in picked) Picked.Add(Choice(a, "you selected it", true));
        Picked[0].IsBase = true;
        HasPicked = Picked.Count > 1;

        foreach (var (a, score) in VariantSuggest.Suggest(current, _pool.Where(p => !_all.ContainsKey(p.Id))))
            Suggested.Add(Choice(a, Why(current, a), false));
        HasSuggested = Suggested.Count > 0;

        _baseName = groups.GroupFor(current.Id)?.Name ?? System.IO.Path.GetFileNameWithoutExtension(current.Name);
        Heading = $"Link other variations to {current.Name}";
        Search();
        Recount();
    }

    private VariantChoice Choice(AssetRecord a, string why, bool ticked)
    {
        if (_all.TryGetValue(a.Id, out var c)) return c;
        c = new VariantChoice(a, why, Recount, ticked);
        _all[a.Id] = c;
        return c;
    }

    private static string Why(AssetRecord main, AssetRecord a)
    {
        var why = new List<string>();
        if (main.PackKey.Length > 0 && main.PackKey.Equals(a.PackKey, StringComparison.OrdinalIgnoreCase)) why.Add("same pack");
        if (string.Equals(System.IO.Path.GetDirectoryName(main.InnerPath ?? main.Path), System.IO.Path.GetDirectoryName(a.InnerPath ?? a.Path), StringComparison.OrdinalIgnoreCase)) why.Add("same folder");
        var shared = VariantSuggest.Words(main.Name).Intersect(VariantSuggest.Words(a.Name)).ToList();
        if (shared.Count > 0) why.Add("name shares " + string.Join(", ", shared.Select(w => $"\"{w}\"")));
        return string.Join(" · ", why);
    }

    public string Heading { get; }
    public ObservableCollection<VariantChoice> Picked { get; } = new();
    public ObservableCollection<VariantChoice> Suggested { get; } = new();
    public ObservableCollection<VariantChoice> Everything { get; } = new();
    public bool HasPicked { get; }
    public bool HasSuggested { get; }
    [ObservableProperty] private string _baseName;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _everythingText = "";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private bool _canLink;

    partial void OnSearchTextChanged(string value) => Search();

    private const int MaxShown = 200;

    private void Search()
    {
        Everything.Clear();
        var words = SearchText.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var hits = _pool.Where(a => words.All(w => a.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || (a.InnerPath ?? a.Path).Contains(w, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var a in hits.Take(MaxShown)) Everything.Add(Choice(a, "", false));
        EverythingText = hits.Count > MaxShown ? $"Showing {MaxShown} of {hits.Count}: type to narrow it down." : $"{hits.Count} model(s)";
    }

    private VariantChoice? Base => Picked.FirstOrDefault(p => p.IsBase && p.Ticked) ?? Picked.FirstOrDefault(p => p.Ticked);

    private List<AssetRecord> Others()
    {
        var b = Base?.Asset;
        return _all.Values.Where(c => c.Ticked && c.Asset != b).Select(c => c.Asset).ToList();
    }

    private void Recount()
    {
        var b = Base;
        var others = Others();
        CanLink = b != null && others.Count > 0;
        Summary = b == null ? "Tick the model to keep as the base."
            : others.Count == 0 ? "Tick the models that are other versions of this one."
            : $"{others.Count} variation(s) will join {b.Name}: {string.Join(", ", others.Take(6).Select(o => o.Name))}{(others.Count > 6 ? "..." : "")}";
    }

    [RelayCommand]
    private void Link()
    {
        if (Base is not { } b || _view.Catalogue is not { } cat || _view.Groups is not { } groups) return;
        var others = Others();
        if (others.Count == 0) return;
        var g = GroupEdit.JoinShapes(cat, groups, b.Asset, others);
        if (!string.IsNullOrWhiteSpace(BaseName)) g.Name = BaseName.Trim();
        CatalogueStore.Save(_view.Paths, cat);
        _view.Rebuild();
        _main.AfterVariantsLinked(b.Asset, g);
        Close();
    }
}
