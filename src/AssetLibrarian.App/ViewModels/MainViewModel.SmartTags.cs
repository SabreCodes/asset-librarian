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
        await Ui.ShowSmartTags(new SmartTagsViewModel(this, plan, SmartScope));
    }

    internal void ApplySmartTags(List<SmartTagSuggestion> chosen)
    {
        if (Catalogue == null || Paths == null) return;
        int files = SmartTagger.Apply(chosen);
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

/// <summary>Row in the smart tag preview: one tag, how many files would get it, and why.</summary>
public partial class SmartTagRow : ObservableObject
{
    public SmartTagRow(string tag, List<SmartTagSuggestion> items)
    {
        Tag = tag; Items = items;
        Files = $"{items.Count:N0} file(s)";
        Why = "From " + string.Join(", ", items.GroupBy(i => i.Why).OrderByDescending(g => g.Count()).Take(3).Select(g => g.Key));
        Examples = string.Join(",  ", items.Take(4).Select(i => i.Asset.Name)) + (items.Count > 4 ? ",  ..." : "");
    }
    public string Tag { get; }
    public List<SmartTagSuggestion> Items { get; }
    public string Files { get; }
    public string Why { get; }
    public string Examples { get; }
    [ObservableProperty] private bool _include = true;
}

public partial class SmartTagsViewModel : DialogBase
{
    private readonly MainViewModel _main;

    public SmartTagsViewModel(MainViewModel main, List<SmartTagSuggestion> plan, string scope)
    {
        _main = main;
        foreach (var g in plan.GroupBy(s => s.Tag, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).ThenBy(g => g.Key))
            Rows.Add(new SmartTagRow(g.Key, g.ToList()));
        Summary = $"{plan.Count:N0} new tag(s) for {plan.Select(s => s.Asset).Distinct().Count():N0} file(s) in {scope.ToLowerInvariant().Replace("whole library", "the whole library")}. " +
                  "Nothing has changed yet. Untick a tag to leave it off every file. Tags only get added: none of your tags are changed or removed, and Revert all takes these back off.";
    }

    public ObservableCollection<SmartTagRow> Rows { get; } = new();
    public string Summary { get; }

    [RelayCommand] private void TickAll() { foreach (var r in Rows) r.Include = true; }
    [RelayCommand] private void UntickAll() { foreach (var r in Rows) r.Include = false; }

    [RelayCommand]
    private void Apply()
    {
        var chosen = Rows.Where(r => r.Include).SelectMany(r => r.Items).ToList();
        Close();
        if (chosen.Count > 0) _main.ApplySmartTags(chosen);
    }
}
