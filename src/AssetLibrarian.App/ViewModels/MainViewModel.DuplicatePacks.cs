using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetLibrarian.Core.Export;
using AssetLibrarian.Core.Import;
using AssetLibrarian.Core.Model;

namespace AssetLibrarian.App.ViewModels;

/// <summary>One copy of a pack in Tools > Duplicate packs. Ticked copies move to _ToDelete.</summary>
public partial class DuplicatePackRow : ObservableObject
{
    public DuplicatePackRow(ImportedPack pack, bool oldest, Action changed)
    {
        Pack = pack; _changed = changed;
        var when = pack.ImportedUtc == default ? "" : $"imported {pack.ImportedUtc.ToLocalTime():d MMM yyyy HH:mm}";
        Label = $"{AlreadyImported.FolderOf(pack) ?? pack.Name}";
        Detail = string.Join(" · ", new[] { when, $"{pack.Files.Count} file(s)", oldest ? "oldest" : null }.Where(x => !string.IsNullOrEmpty(x)));
    }
    private readonly Action _changed;
    public ImportedPack Pack { get; }
    public string Label { get; }
    public string Detail { get; }
    [ObservableProperty] private bool _ticked;
    partial void OnTickedChanged(bool value) => _changed();
}

/// <summary>A pack that's in the library more than once.</summary>
public sealed class DuplicatePackSetItem
{
    public DuplicatePackSetItem(DuplicatePackSet set, Action changed)
    {
        Set = set;
        Title = $"{set.Packs[0].Name}  ·  {set.Packs[0].Vendor}  ·  {set.Packs.Count} copies";
        Reason = set.Reason;
        Rows = set.Packs.Select((p, i) => new DuplicatePackRow(p, i == 0, changed)).ToList();
    }
    public DuplicatePackSet Set { get; }
    public string Title { get; }
    public string Reason { get; }
    public List<DuplicatePackRow> Rows { get; }
}

/// <summary>Tools > Duplicate packs: find packs imported more than once and move the copies you tick to _ToDelete.</summary>
public partial class MainViewModel
{
    public ObservableCollection<DuplicatePackSetItem> DuplicatePackSets { get; } = new();
    [ObservableProperty] private string _duplicatePacksText = "";
    [ObservableProperty] private bool _duplicatePacksFound;
    [ObservableProperty] private bool _canRemoveDuplicatePacks;
    // The library the check was made in: the list is only acted on there.
    private Catalogue? _duplicatePacksCatalogue;

    private void DuplicatePackTicksChanged()
    {
        int n = DuplicatePackSets.Sum(s => s.Rows.Count(r => r.Ticked));
        CanRemoveDuplicatePacks = n > 0;
        RemoveDuplicatePacksText = n == 0 ? "Move ticked copies to _ToDelete" : $"Move {n} ticked cop{(n == 1 ? "y" : "ies")} to _ToDelete";
    }
    [ObservableProperty] private string _removeDuplicatePacksText = "Move ticked copies to _ToDelete";

    /// <summary>Lists packs that are in the library more than once. Nothing changes.</summary>
    [RelayCommand]
    private async Task CheckDuplicatePacks()
    {
        if (!NeedOneLibrary()) return;
        var cat = Catalogue!; var paths = Paths!;
        List<DuplicatePackSet>? sets = null;
        await RunBusy("Looking for duplicate packs", async ct => sets = await Task.Run(() => AlreadyImported.FindSets(cat, paths), ct));
        if (sets == null) return;
        ShowDuplicatePacks(sets, cat);
        Status = DuplicatePacksText.Split('\n')[0];
    }

    private void ShowDuplicatePacks(List<DuplicatePackSet> sets, Catalogue cat)
    {
        DuplicatePackSets.Clear();
        foreach (var s in sets) DuplicatePackSets.Add(new DuplicatePackSetItem(s, DuplicatePackTicksChanged));
        _duplicatePacksCatalogue = cat;
        DuplicatePacksFound = sets.Count > 0;
        int copies = sets.Sum(s => s.Packs.Count - 1);
        DuplicatePacksText = sets.Count == 0
            ? "No pack is in this library more than once."
            : $"{sets.Count} pack(s) are in the library more than once ({copies} extra cop{(copies == 1 ? "y" : "ies")}). Tick the copies to remove. Each pack always keeps at least one copy. Nothing has changed yet.";
        DuplicatePackTicksChanged();
    }

    /// <summary>Ticks every copy except the oldest of each pack (usually the ones in "Pack (2)" folders).</summary>
    [RelayCommand]
    private void TickNewerDuplicatePacks()
    {
        foreach (var s in DuplicatePackSets)
            for (int i = 0; i < s.Rows.Count; i++) s.Rows[i].Ticked = i > 0;
    }

    [RelayCommand]
    private void UntickDuplicatePacks()
    {
        foreach (var r in DuplicatePackSets.SelectMany(s => s.Rows)) r.Ticked = false;
    }

    /// <summary>Moves the ticked copies to _ToDelete in one batch: one Put back (or Undo) brings them all back.</summary>
    [RelayCommand]
    private async Task RemoveDuplicatePacks()
    {
        if (Catalogue == null || Paths == null) return;
        var cat = Catalogue; var paths = Paths;
        if (!ReferenceEquals(cat, _duplicatePacksCatalogue))
        {
            DuplicatePackSets.Clear(); DuplicatePacksFound = false; DuplicatePackTicksChanged();
            DuplicatePacksText = "You changed library since the check. Press Check again first.";
            return;
        }
        var ids = DuplicatePackSets.SelectMany(s => s.Rows).Where(r => r.Ticked).Select(r => r.Pack.Id).ToHashSet();
        if (ids.Count == 0) return;
        var sets = DuplicatePackSets.Select(s => s.Set).ToList();
        if (Ui != null && !await Ui.Ask("Remove duplicate packs",
                $"Move {ids.Count} pack cop{(ids.Count == 1 ? "y" : "ies")} to _ToDelete? Nothing is deleted for good: Put back on the Delete list page (or Undo) brings them all back.",
                "Move to _ToDelete", "Cancel")) return;
        (int Packs, int Moved, List<string> Problems, string? Batch)? result = null;
        await RunBusy("Moving duplicate packs to _ToDelete", async ct =>
        {
            result = await Task.Run(() => AlreadyImported.RemoveCopies(sets, ids, cat, paths, DateTime.Now), ct);
            await Task.Run(() => CatalogueStore.Save(paths, cat), ct);
        });
        if (result is not { } r)
        {
            // Didn't run (the app was busy with something else) or failed: the status bar says which. Nothing moved.
            if (!IsBusy) DuplicatePacksText = Status;
            else DuplicatePacksText = "The app is busy with something else. Wait for it to finish, then try again. Nothing has moved.";
            return;
        }
        AfterCatalogueChanged();
        RefreshBins();
        RefreshPacks(filter: false); RefreshPackCards();
        var left = AlreadyImported.FindSets(cat, paths);
        ShowDuplicatePacks(left, cat);
        DuplicatePacksText = $"Moved {r.Packs} pack cop{(r.Packs == 1 ? "y" : "ies")} ({r.Moved:N0} file(s)) to _ToDelete. Put back on the Delete list page brings them back."
                             + (r.Problems.Count > 0 ? $"\n{r.Problems.Count} problem(s):\n" + string.Join("\n", r.Problems.Take(20).Select(p => "• " + p)) : "")
                             + (left.Count > 0 ? $"\n{left.Count} pack(s) still have more than one copy (listed below)." : "");
        Status = DuplicatePacksText.Split('\n')[0];
    }
}
