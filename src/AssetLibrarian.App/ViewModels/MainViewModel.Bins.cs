using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetLibrarian.Core.Export;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using AssetLibrarian.Core.Projects;

namespace AssetLibrarian.App.ViewModels;

/// <summary>One lot of files in _ToDelete: a delete, an import's archive, or a removal from a project.</summary>
public sealed class BinItem
{
    public string Title { get; init; } = "";
    public string Detail { get; init; } = "";
    public int Files { get; init; }
    public long Bytes { get; init; }
    public LibraryPaths Library { get; init; } = null!;
    /// <summary>Journal batch (deletes, imports) or null for a project removal folder.</summary>
    public string? Batch { get; init; }
    public string? Folder { get; init; }
    public DateTime Time { get; init; }
    public System.Windows.Input.ICommand PutBackCommand { get; init; } = null!;
    public System.Windows.Input.ICommand DeleteCommand { get; init; } = null!;
}

/// <summary>The Delete list page: what's in _ToDelete, with Put back and Delete permanently for each lot.</summary>
public partial class MainViewModel
{
    public ObservableCollection<BinItem> Bins { get; } = new();
    [ObservableProperty] private string _binsSummary = "";
    [ObservableProperty] private bool _purgePending;
    [ObservableProperty] private string _purgeText = "";
    private BinItem? _purge;

    public IReadOnlyList<string> BinSortChoices { get; } = new[] { "Newest first", "Oldest first", "Name A to Z", "Size (largest first)" };
    [ObservableProperty] private string _binSort = "Newest first";
    partial void OnBinSortChanged(string value)
    {
        var sorted = SortBins(Bins).ToList();
        Bins.Clear(); foreach (var b in sorted) Bins.Add(b);
    }

    private IEnumerable<BinItem> SortBins(IEnumerable<BinItem> bins) => BinSort switch
    {
        "Oldest first" => bins.OrderBy(b => b.Time),
        "Name A to Z" => bins.OrderBy(b => b.Title, AssetLibrarian.Core.Preview.NaturalOrder.Instance).ThenByDescending(b => b.Time),
        "Size (largest first)" => bins.OrderByDescending(b => b.Bytes),
        _ => bins.OrderByDescending(b => b.Time),
    };

    public void RefreshBins()
    {
        Bins.Clear();
        foreach (var lib in Settings.Libraries.Where(l => Directory.Exists(l.Root)).Select(l => new LibraryPaths(l.Root)))
        {
            foreach (var b in LibraryDelete.Bins(lib))
                Add(new BinItem { Title = b.Label, Files = b.Files, Bytes = b.Bytes, Library = lib, Batch = b.Batch, Time = b.Time });
            foreach (var dir in ProjectSync.RemovalBatches(lib))
            {
                var (files, bytes) = LibraryDelete.FolderSize(dir);
                if (files == 0) continue;
                var name = Path.GetFileName(Path.GetDirectoryName(dir)) ?? "Removed from a project";
                Add(new BinItem { Title = name, Files = files, Bytes = bytes, Library = lib, Folder = dir, Time = Directory.GetLastWriteTime(dir) });
            }
        }
        var sorted = SortBins(Bins).ToList();
        Bins.Clear(); foreach (var b in sorted) Bins.Add(b);
        BinsSummary = Bins.Count == 0 ? "_ToDelete is empty: nothing waiting to be deleted."
            : $"{Bins.Count} lot(s) in _ToDelete, {Bins.Sum(b => b.Files):N0} file(s), {CatalogueExporter.Bytes(Bins.Sum(b => b.Bytes))}. Put back returns them; Delete permanently removes them for good.";

        void Add(BinItem template)
        {
            BinItem item = null!;
            item = new BinItem
            {
                Title = template.Title, Files = template.Files, Bytes = template.Bytes, Library = template.Library, Batch = template.Batch,
                Folder = template.Folder, Time = template.Time,
                Detail = $"{template.Files:N0} file(s) · {CatalogueExporter.Bytes(template.Bytes)} · {template.Time:d MMM yyyy, h:mm tt}" + (Settings.Libraries.Count > 1 ? $" · {LibraryEntry.DefaultName(template.Library.Root)}" : ""),
                PutBackCommand = new AsyncRelayCommand(() => PutBackBin(item)),
                DeleteCommand = new RelayCommand(() => AskPurge(item)),
            };
            Bins.Add(item);
        }
    }

    private async Task PutBackBin(BinItem b)
    {
        await RunBusy("Putting back", async ct =>
        {
            if (b.Batch != null)
            {
                var view = _views.FirstOrDefault(v => AppSettings.SamePath(v.Paths.Root, b.Library.Root));
                var fails = await Task.Run(() => new FileOps(b.Library).Undo(b.Batch, view?.Catalogue), ct);
                if (view?.Catalogue != null) { view.Catalogue.RekeyPacks(); await Task.Run(() => CatalogueStore.Save(view.Paths, view.Catalogue), ct); view.Rebuild(); }
                Status = fails.Count == 0 ? $"Put back {b.Files} file(s): \"{b.Title}\"." : $"Put back, but {fails.Count} file(s) couldn't go back: {fails[0].From}: {fails[0].Reason}";
            }
            else if (b.Folder != null)
            {
                var (n, problems) = await Task.Run(() => ProjectSync.PutBack(b.Folder), ct);
                Status = $"Put back {n} file(s) into the project and linked the assets again." + (problems.Count > 0 ? $" {problems.Count} left in _ToDelete: {problems[0]}" : "");
            }
        });
        RefreshPacks(filter: false); ApplyFilter(); RefreshBins();
    }

    private void AskPurge(BinItem b)
    {
        _purge = b;
        PurgeText = $"Permanently delete \"{b.Title}\": {b.Files:N0} file(s), {CatalogueExporter.Bytes(b.Bytes)}? This can't be undone, and they don't go to the Windows Recycle Bin.";
        PurgePending = true;
    }

    [RelayCommand] private void CancelPurge() { PurgePending = false; _purge = null; }

    [RelayCommand]
    private async Task ConfirmPurge()
    {
        if (_purge is not { } b) return;
        PurgePending = false; _purge = null;
        await RunBusy("Deleting permanently", async ct =>
        {
            var view = _views.FirstOrDefault(v => AppSettings.SamePath(v.Paths.Root, b.Library.Root));
            int n = b.Batch != null
                ? await Task.Run(() => LibraryDelete.PurgeBatch(b.Library, b.Batch, view?.Catalogue), ct)
                : await Task.Run(() => LibraryDelete.PurgeFolder(b.Library, b.Folder!), ct);
            if (view?.Catalogue != null) { await Task.Run(() => CatalogueStore.Save(view.Paths, view.Catalogue), ct); view.Rebuild(); }
            Status = $"Permanently deleted {n:N0} file(s) (\"{b.Title}\").";
        });
        RefreshBins();
    }
}
