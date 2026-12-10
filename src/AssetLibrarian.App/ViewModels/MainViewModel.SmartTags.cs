using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetLibrarian.Core.Import;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using AssetLibrarian.Core.Scanning;

namespace AssetLibrarian.App.ViewModels;

/// <summary>One smart tag on the selected asset, in the Library's "smart tags" pop-up.</summary>
public partial class SmartTagChip(string tag, Action<string> remove) : ObservableObject
{
    public string Tag { get; } = tag;
    [RelayCommand] private void Remove() => remove(Tag);
}

/// <summary>Tools &gt; Smart tagging, and the smart tags pop-up in the Library's details panel.</summary>
public partial class MainViewModel
{
    public const string WholeLibrary = "Whole library";

    public ObservableCollection<string> SmartScopeChoices { get; } = new() { WholeLibrary };
    [ObservableProperty] private string _smartScope = WholeLibrary;
    [ObservableProperty] private bool _smartUseAi;
    [ObservableProperty] private bool _smartAiOnlyUntagged = true;
    [ObservableProperty] private string _smartTagText = "";

    public bool SmartAiReady => Settings.AiService() is { Problem: null };
    public string SmartAiNote => SmartAiReady
        ? "Uses the AI service you set up in Settings. Only file names, folders and pack names are sent, never the files. Your service may charge per request."
        : "No AI service set up. To use one (yours, with your own key), go to Settings > Smart tagging AI service.";

    /// <summary>Smart tags on the selected asset, for the pop-up beside Tags.</summary>
    public ObservableCollection<SmartTagChip> CurrentSmartTags { get; } = new();
    [ObservableProperty] private string _smartTagsButton = "";

    private string? SmartPackKey => SmartScope == WholeLibrary || Catalogue == null ? null
        : Catalogue.Packs.FirstOrDefault(p => PackLabel(p) == SmartScope)?.Key;

    private static string PackLabel(PackInfo p) => p.Name == p.Key ? p.Name : $"{p.Name}  ({p.Key})";

    internal void RefreshSmartTagCard()
    {
        var keep = SmartScope;
        SmartScopeChoices.Clear();
        SmartScopeChoices.Add(WholeLibrary);
        if (Catalogue != null)
            foreach (var p in Catalogue.Packs.Where(p => !PackDetector.InQuarantine(p.Key)).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
                SmartScopeChoices.Add(PackLabel(p));
        SmartScope = SmartScopeChoices.Contains(keep) ? keep : WholeLibrary;
        OnPropertyChanged(nameof(SmartAiReady));
        OnPropertyChanged(nameof(SmartAiNote));
        if (!SmartAiReady) SmartUseAi = false;
        SmartTagText = Catalogue == null ? "" : SmartTagger.Count(Catalogue) is var n && n > 0
            ? $"{n:N0} smart tag(s) in this library so far." : "No smart tags in this library yet.";
    }

    /// <summary>Works out the tags (rules, then optionally the user's AI service) and opens the preview. Changes nothing.</summary>
    [RelayCommand]
    private async Task PreviewSmartTags()
    {
        if (Ui == null || !NeedOneLibrary()) return;
        var cat = Catalogue!; var paths = Paths!; var pack = SmartPackKey;
        var ai = SmartUseAi ? Settings.AiService() : null;
        if (ai != null && ai.Problem is { } problem) { Status = "AI service: " + problem; return; }

        List<SmartTagSuggestion> plan = new();
        bool cancelled = true;
        await RunBusy("Working out smart tags", async ct =>
        {
            plan = await Task.Run(() => SmartTagger.Plan(cat, pack, r => r.InnerPath == null && r.Size < 100_000 && File.Exists(paths.Full(r.Path)) ? File.ReadAllText(paths.Full(r.Path)) : null), ct);
            if (ai != null)
            {
                var placed = plan.Where(s => SmartTagger.IsCategory(s.Tag)).Select(s => s.Asset).ToHashSet();
                var ask = SmartTagger.InScope(cat, pack)
                    .Where(a => a.Kind is not (AssetKind.Archive or AssetKind.UnityPackage))
                    .Where(a => !SmartAiOnlyUntagged || (!placed.Contains(a) && !a.Tags.Any(SmartTagger.IsCategory))).ToList();
                int requests = SmartTagAi.Requests(ask.Count);
                if (ask.Count > 0 && (requests <= 5 || await Ui.Ask("Ask your AI service?",
                        $"{ask.Count:N0} file names would go to your AI service in {requests:N0} requests. Your service may charge for each one. Only names, folders and pack names are sent, never the files.",
                        "Ask it", "Skip the AI")))
                {
                    var packs = cat.PackIndex();
                    var vocab = cat.Assets.SelectMany(a => a.Tags).Concat(plan.Select(s => s.Tag)).Where(SmartTagger.IsCategory);
                    var progress = new Progress<string>(s => Status = s);
                    var extra = await new SmartTagAi(ai).SuggestAsync(ask, a => packs.GetValueOrDefault(a.PackKey)?.Name ?? PackDetector.NiceName(a.PackKey), vocab, progress, ct);
                    var have = plan.Select(s => (s.Asset, s.Tag.ToLowerInvariant())).ToHashSet();
                    plan.AddRange(extra.Where(s => SmartTagger.Wanted(s.Asset, s.Tag) && have.Add((s.Asset, s.Tag.ToLowerInvariant()))));
                }
            }
            cancelled = false;
        });
        if (cancelled) return;
        if (plan.Count == 0) { SmartTagText = "Nothing new to add: every file already has the tags Smart Tagging can work out."; Status = SmartTagText; return; }
        Status = $"{plan.Count:N0} smart tag(s) ready to review. Nothing has changed yet.";
        await Ui.ShowSmartTags(new SmartTagsViewModel(this, plan, SmartScope, Catalogue?.PackIndex()));
    }

    internal void ApplySmartTags(List<SmartTagSuggestion> chosen, List<SmartTagSuggestion>? own = null)
    {
        if (Catalogue == null || Paths == null) return;
        int files = SmartTagger.Apply(chosen);
        // Tags typed in on the review are the user's own: added as normal tags, so Revert all leaves them.
        foreach (var o in own ?? new())
            if (!o.Asset.Tags.Contains(o.Tag, StringComparer.OrdinalIgnoreCase)) o.Asset.Tags.Add(o.Tag);
        CatalogueStore.Save(Paths, Catalogue);
        AfterCatalogueChanged();
        Status = $"Smart tags added to {files:N0} file(s). Revert all on Tools > Smart tagging takes them back off.";
    }

    /// <summary>Takes every smart tag off (in the chosen pack, or the whole library). The user's own tags stay.</summary>
    [RelayCommand]
    private async Task RevertSmartTags()
    {
        if (Ui == null || !NeedOneLibrary()) return;
        var pack = SmartPackKey;
        int n = SmartTagger.Count(Catalogue!, pack);
        if (n == 0) { SmartTagText = "There are no smart tags to take off here."; return; }
        if (!await Ui.Ask("Revert all smart tags?", $"Takes {n:N0} smart tag(s) off {(pack == null ? "every file in this library" : SmartScope)}. Tags you added yourself stay. No files change.",
                "Revert all", "Cancel")) return;
        int files = SmartTagger.RevertAll(Catalogue!, pack);
        CatalogueStore.Save(Paths!, Catalogue!);
        AfterCatalogueChanged();
        Status = $"Smart tags taken off {files:N0} file(s).";
    }

    private void ShowSmartTagsOf(AssetItem? item)
    {
        CurrentSmartTags.Clear();
        if (item != null) foreach (var t in SmartTagger.Current(item.Record)) CurrentSmartTags.Add(new SmartTagChip(t, RemoveSmartTag));
        SmartTagsButton = CurrentSmartTags.Count == 0 ? "" : $"✨ {CurrentSmartTags.Count} smart";
    }

    private void RemoveSmartTag(string tag)
    {
        if (Current is not { } item) return;
        SmartTagger.Remove(item.Record, tag);
        if (item.View?.Catalogue != null) CatalogueStore.Save(item.View.Paths, item.View.Catalogue);
        EditTags = string.Join(", ", item.Record.Tags);
        Details = DescribeAsset(item);
        ShowSmartTagsOf(item);
        Status = $"Removed the smart tag {tag}. Smart Tagging won't suggest it for this file again.";
    }

    [RelayCommand]
    private void RemoveAllSmartTagsHere()
    {
        if (Current is not { } item) return;
        foreach (var t in SmartTagger.Current(item.Record)) SmartTagger.Remove(item.Record, t);
        if (item.View?.Catalogue != null) CatalogueStore.Save(item.View.Paths, item.View.Catalogue);
        EditTags = string.Join(", ", item.Record.Tags);
        Details = DescribeAsset(item);
        ShowSmartTagsOf(item);
        Status = "Removed every smart tag from this file.";
    }
}

/// <summary>One suggested tag on one file. By file and By tag show the same picks, so a tick in one shows in the other.</summary>
public partial class SmartPick : ObservableObject
{
    public SmartPick(SmartTagSuggestion s, SmartFileRow file, bool userAdded = false) { Suggestion = s; File = file; UserAdded = userAdded; }
    public SmartTagSuggestion Suggestion { get; }
    public SmartFileRow File { get; }
    public SmartTagRow? Row { get; set; }
    /// <summary>Typed in by the user in the review: added as their own tag, not a smart one.</summary>
    public bool UserAdded { get; }
    public string Tag => Suggestion.Tag;
    public string Why => UserAdded ? "added by you" : "from " + Suggestion.Why;
    [ObservableProperty] private bool _include = true;
    partial void OnIncludeChanged(bool value) { File.Delta(value ? 1 : -1); Row?.Delta(value ? 1 : -1); }
}

/// <summary>By tag: one tag, how many files would get it, and why. Its tick covers every file (part-ticked when mixed).</summary>
public partial class SmartTagRow : ObservableObject
{
    public SmartTagRow(string tag, List<SmartPick> picks, Action<SmartTagRow>? toggle = null)
    {
        Tag = tag; Picks = picks; _toggle = toggle;
        foreach (var p in picks) p.Row = this;
        _ticked = picks.Count(p => p.Include);
        Why = "From " + string.Join(", ", picks.GroupBy(i => i.Suggestion.Why).OrderByDescending(g => g.Count()).Take(3).Select(g => g.Key));
        Examples = string.Join(",  ", picks.Take(4).Select(i => i.Suggestion.Asset.Name)) + (picks.Count > 4 ? ",  ..." : "");
    }
    public string Tag { get; }
    public List<SmartPick> Picks { get; }
    public string Files => $"{Picks.Count:N0} file(s)";
    public string Why { get; }
    public string Examples { get; }
    private int _ticked;
    private bool _bulk;
    /// <summary>Ticked on every file, none, or some (null).</summary>
    public bool? Include
    {
        get => _ticked == 0 ? false : _ticked == Picks.Count ? true : null;
        set
        {
            if (value == null) value = false; // clicking a part-ticked box unticks it, like Explorer
            _bulk = true;
            foreach (var p in Picks) p.Include = value.Value;
            _bulk = false;
            OnPropertyChanged();
        }
    }
    public void Delta(int d) { _ticked += d; if (!_bulk) OnPropertyChanged(nameof(Include)); }
    private readonly Action<SmartTagRow>? _toggle;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Chevron))] private bool _isOpen;
    public string Chevron => IsOpen ? "▾" : "▸";
    [RelayCommand] private void Toggle() => _toggle?.Invoke(this);
}

/// <summary>By tag, under an opened tag: more files than are listed (search to find the others).</summary>
public sealed record SmartMoreRow(string Text);

/// <summary>By file: one file and the tags it would get, opened to tick them one by one or add more.</summary>
public partial class SmartFileRow : ObservableObject
{
    public SmartFileRow(AssetRecord asset, string pack, Action<SmartFileRow> toggle) { Asset = asset; Pack = pack; _toggle = toggle; }
    private readonly Action<SmartFileRow> _toggle;
    public AssetRecord Asset { get; }
    public string Name => Asset.Name;
    public string Pack { get; }
    public string Where => (Asset.InnerPath != null ? "in " + System.IO.Path.GetFileName(Asset.Path) : System.IO.Path.GetDirectoryName(Asset.Path)?.Replace('\\', '/') ?? "") + " · " + Pack;
    public List<SmartPick> Picks { get; } = new();
    public SmartAddRow AddRow => _add ??= new SmartAddRow(this);
    private SmartAddRow? _add;
    private int _ticked;
    private bool _bulk;
    public void Counted() { _ticked = Picks.Count(p => p.Include); Changed(); }
    public bool? Include
    {
        get => _ticked == 0 ? false : _ticked == Picks.Count ? true : null;
        set
        {
            if (value == null) value = false;
            _bulk = true;
            foreach (var p in Picks) p.Include = value.Value;
            _bulk = false;
            Changed();
        }
    }
    public void Delta(int d) { _ticked += d; if (!_bulk) Changed(); }
    private void Changed() { OnPropertyChanged(nameof(Include)); OnPropertyChanged(nameof(TagsText)); }
    /// <summary>"3 of 4 tags: Vehicle/Car, Style/Low poly, ..."</summary>
    public string TagsText
    {
        get
        {
            var on = Picks.Where(p => p.Include).Select(p => p.Tag).ToList();
            var head = on.Count == Picks.Count ? $"{Picks.Count} tag{(Picks.Count == 1 ? "" : "s")}" : $"{on.Count} of {Picks.Count} tags";
            return head + (on.Count > 0 ? ": " + string.Join(", ", on.Take(6)) + (on.Count > 6 ? ", ..." : "") : "");
        }
    }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Chevron))] private bool _isOpen;
    public string Chevron => IsOpen ? "▾" : "▸";
    [RelayCommand] private void Toggle() => _toggle(this);
}

/// <summary>The last line of an opened file: a box to add tags Smart Tagging missed.</summary>
public partial class SmartAddRow : ObservableObject
{
    public SmartAddRow(SmartFileRow file) { File = file; }
    public SmartFileRow File { get; }
    [ObservableProperty] private string _text = "";
    public Action<SmartAddRow>? Added { get; set; }
    [RelayCommand] private void Add() => Added?.Invoke(this);
}

public partial class SmartTagsViewModel : DialogBase
{
    private readonly MainViewModel _main;
    private readonly List<SmartFileRow> _files;

    public SmartTagsViewModel(MainViewModel main, List<SmartTagSuggestion> plan, string scope, IReadOnlyDictionary<string, PackInfo>? packs = null)
    {
        _main = main;
        var byFile = new Dictionary<AssetRecord, SmartFileRow>(ReferenceEqualityComparer.Instance);
        var picks = new List<SmartPick>();
        foreach (var s in plan)
        {
            if (!byFile.TryGetValue(s.Asset, out var f))
                byFile[s.Asset] = f = new SmartFileRow(s.Asset, packs?.GetValueOrDefault(s.Asset.PackKey)?.Name ?? s.Asset.PackKey, ToggleFile);
            var p = new SmartPick(s, f);
            f.Picks.Add(p);
            picks.Add(p);
        }
        _files = byFile.Values.ToList();
        foreach (var f in _files) { f.Counted(); f.AddRow.Added = AddTag; }
        _tagRows = picks.GroupBy(p => p.Tag, StringComparer.OrdinalIgnoreCase).Select(g => new SmartTagRow(g.Key, g.ToList(), ToggleTag)).ToList();
        Summary = $"{plan.Count:N0} new tag(s) for {_files.Count:N0} file(s) in {scope.ToLowerInvariant().Replace("whole library", "the whole library")}. " +
                  "Nothing has changed yet. Open a file to untick its tags or add ones it missed, or switch to By tag to untick a tag on every file at once. " +
                  "Smart tags only get added: none of your tags are changed or removed, and Revert all takes them back off.";
        FillFiles();
        FillTags();
    }

    public string Summary { get; }

    // ---------- By file or by tag ----------
    public IReadOnlyList<string> ViewChoices { get; } = new[] { "By file", "By tag" };
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ByFile))] private string _view = "By file";
    public bool ByFile => View == "By file";

    public IReadOnlyList<string> FileSortChoices { get; } = new[] { "Name A to Z", "Name Z to A", "Most tags first", "Pack" };
    public IReadOnlyList<string> TagSortChoices { get; } = new[] { "Tag A to Z", "Tag Z to A", "Most files first" };
    [ObservableProperty] private string _fileSort = "Name A to Z";
    [ObservableProperty] private string _tagSort = "Tag A to Z";
    partial void OnFileSortChanged(string value) => FillFiles();
    partial void OnTagSortChanged(string value) => FillTags();
    [ObservableProperty] private string _search = "";
    partial void OnSearchChanged(string value) { FillFiles(); FillTags(); }

    /// <summary>By file: file rows, each followed by its tags and an add box while it's open.</summary>
    public ObservableCollection<object> FileRows { get; } = new();
    private readonly List<SmartTagRow> _tagRows;
    /// <summary>By tag rows for tags typed in (kept apart from the smart ones, so their "why" stays right).</summary>
    private readonly Dictionary<string, SmartTagRow> _addedRows = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>By tag: tag rows, each followed by the files that would get it while it's open.</summary>
    public ObservableCollection<object> Rows { get; } = new();
    /// <summary>The most files listed under one opened tag.</summary>
    public const int MaxFilesUnderTag = 2000;
    public const int MaxFiles = 20000;
    [ObservableProperty] private string _shownText = "";

    private void FillFiles()
    {
        var n = AssetLibrarian.Core.Preview.NaturalOrder.Instance;
        var words = Search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var q = _files.Where(f => words.All(w => f.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || f.Pack.Contains(w, StringComparison.OrdinalIgnoreCase)
                                               || f.Picks.Any(p => p.Tag.Contains(w, StringComparison.OrdinalIgnoreCase))));
        q = FileSort switch
        {
            "Name Z to A" => q.OrderByDescending(f => f.Name, n),
            "Most tags first" => q.OrderByDescending(f => f.Picks.Count).ThenBy(f => f.Name, n),
            "Pack" => q.OrderBy(f => f.Pack, n).ThenBy(f => f.Name, n),
            _ => q.OrderBy(f => f.Name, n),
        };
        var list = q.ToList();
        FileRows.Clear();
        foreach (var f in list.Take(MaxFiles))
        {
            FileRows.Add(f);
            if (f.IsOpen) foreach (var x in Children(f)) FileRows.Add(x);
        }
        ShownText = list.Count > MaxFiles ? $"Showing the first {MaxFiles:N0} of {list.Count:N0} files: search to narrow it down." : $"{list.Count:N0} file(s)";
    }

    private void FillTags()
    {
        var n = AssetLibrarian.Core.Preview.NaturalOrder.Instance;
        var words = Search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var q = _tagRows.Where(r => words.All(w => r.Tag.Contains(w, StringComparison.OrdinalIgnoreCase)));
        q = TagSort switch
        {
            "Tag Z to A" => q.OrderByDescending(r => r.Tag, n),
            "Most files first" => q.OrderByDescending(r => r.Picks.Count).ThenBy(r => r.Tag, n),
            _ => q.OrderBy(r => r.Tag, n),
        };
        Rows.Clear();
        foreach (var r in q)
        {
            Rows.Add(r);
            if (r.IsOpen) foreach (var x in TagChildren(r)) Rows.Add(x);
        }
    }

    /// <summary>The files a tag would go on, A to Z (each with its own tick).</summary>
    private static IEnumerable<object> TagChildren(SmartTagRow r)
    {
        var picks = r.Picks.OrderBy(p => p.File.Name, AssetLibrarian.Core.Preview.NaturalOrder.Instance).ToList();
        foreach (var p in picks.Take(MaxFilesUnderTag)) yield return p;
        if (picks.Count > MaxFilesUnderTag)
            yield return new SmartMoreRow($"...and {picks.Count - MaxFilesUnderTag:N0} more files. Its tick above covers them all.");
    }

    /// <summary>Opens or closes a tag in place, showing the files that would get it.</summary>
    public void ToggleTag(SmartTagRow r)
    {
        var at = Rows.IndexOf(r);
        r.IsOpen = !r.IsOpen;
        if (at < 0) return;
        if (r.IsOpen) { int i = at + 1; foreach (var x in TagChildren(r)) Rows.Insert(i++, x); }
        else while (at + 1 < Rows.Count && Rows[at + 1] is not SmartTagRow) Rows.RemoveAt(at + 1);
    }

    private static IEnumerable<object> Children(SmartFileRow f) =>
        f.Picks.OrderBy(p => p.Tag, AssetLibrarian.Core.Preview.NaturalOrder.Instance).Cast<object>().Append(f.AddRow);

    /// <summary>Opens or closes a file in place.</summary>
    public void ToggleFile(SmartFileRow f)
    {
        var at = FileRows.IndexOf(f);
        f.IsOpen = !f.IsOpen;
        if (at < 0) return;
        if (f.IsOpen) { int i = at + 1; foreach (var x in Children(f)) FileRows.Insert(i++, x); }
        else while (at + 1 < FileRows.Count && FileRows[at + 1] is not SmartFileRow) FileRows.RemoveAt(at + 1);
    }

    /// <summary>Adds the typed tags to the file (as your own tags, when you click Add ticked tags).</summary>
    private void AddTag(SmartAddRow row)
    {
        var f = row.File;
        var at = FileRows.IndexOf(row);
        foreach (var tag in Tags.Parse(row.Text))
        {
            if (f.Picks.Any(p => p.Tag.Equals(tag, StringComparison.OrdinalIgnoreCase)) || f.Asset.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase)) continue;
            var p = new SmartPick(new SmartTagSuggestion(f.Asset, tag, "you"), f, userAdded: true);
            f.Picks.Add(p);
            f.Delta(1);
            if (at >= 0) FileRows.Insert(at++, p);
            // Show it in By tag too, so it can be unticked there.
            var old = _addedRows.GetValueOrDefault(tag);
            if (old != null) _tagRows.Remove(old);
            var tagRow = new SmartTagRow(tag, (old?.Picks ?? new()).Append(p).ToList(), ToggleTag) { IsOpen = old?.IsOpen ?? false };
            _addedRows[tag] = tagRow;
            _tagRows.Add(tagRow);
        }
        row.Text = "";
        FillTags();
    }

    [RelayCommand] private void TickAll() { foreach (var f in _files) f.Include = true; RefreshTagTicks(); }
    [RelayCommand] private void UntickAll() { foreach (var f in _files) f.Include = false; RefreshTagTicks(); }
    private void RefreshTagTicks() { foreach (var r in _tagRows) r.Delta(0); }

    /// <summary>The picks that would be added (smart ones, and the ones typed in).</summary>
    public (List<SmartTagSuggestion> Smart, List<SmartTagSuggestion> Own) Chosen()
    {
        var on = _files.SelectMany(f => f.Picks).Where(p => p.Include).ToList();
        return (on.Where(p => !p.UserAdded).Select(p => p.Suggestion).ToList(), on.Where(p => p.UserAdded).Select(p => p.Suggestion).ToList());
    }

    [RelayCommand]
    private void Apply()
    {
        var (smart, own) = Chosen();
        Close();
        if (smart.Count > 0 || own.Count > 0) _main.ApplySmartTags(smart, own);
    }
}
