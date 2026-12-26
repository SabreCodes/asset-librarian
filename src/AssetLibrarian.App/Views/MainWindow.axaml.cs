using Avalonia.Controls;
using Avalonia.Platform.Storage;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Windowing;
using AssetLibrarian.App.ViewModels;
using AssetLibrarian.App.Views.Pages;

namespace AssetLibrarian.App.Views;

/// <summary>
/// Windows 11 style shell: a sidebar (NavigationView) on the left and one page per section. Tool results
/// (tidy-up preview, duplicates, delete review) open as full pages inside their section.
/// </summary>
public partial class MainWindow : AppWindow, IUiHost
{
    private readonly Dictionary<string, Control> _pages;
    private TaskCompletionSource<string?>? _undoPick;

    public MainWindow()
    {
        InitializeComponent();
        _pages = new()
        {
            ["library"] = LibraryPage, ["source"] = LibraryPage, ["packs"] = PacksPage, ["import"] = ImportPage, ["tools"] = ToolsPage,
            ["deletes"] = DeletesPage, ["history"] = HistoryPage, ["unity"] = UnityPage,
            ["settings"] = SettingsPage,
        };

        // Mica on Windows 11; elsewhere the normal solid background stays.
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            TransparencyLevelHint = new[] { WindowTransparencyLevel.Mica, WindowTransparencyLevel.None };
            Background = Avalonia.Media.Brushes.Transparent;
        }

        DataContextChanged += (_, _) => { if (DataContext is MainViewModel vm) vm.Ui = this; };
        RightClick.Failed += msg => { if (DataContext is MainViewModel vm) vm.Status = msg; };
        Nav.SelectionChanged += (_, e) =>
        {
            var tag = e.IsSettingsSelected ? "settings" : (e.SelectedItem as NavigationViewItem)?.Tag as string ?? "library";
            ShowPage(tag);
        };
        Nav.SelectedItem = Nav.MenuItems.OfType<NavigationViewItem>().First();

        HistoryList.SelectionChanged += (_, _) => UndoSelected.IsEnabled = _undoPick != null && HistoryList.SelectedItem != null;
        UndoSelected.Click += (_, _) => UndoPicked();
        HistorySortBox.SelectionChanged += (_, _) =>
        {
            if (DataContext is not MainViewModel vm || HistoryList.ItemsSource == null) return;
            var keep = HistoryList.SelectedItem;
            HistoryList.ItemsSource = vm.SortedHistory();
            HistoryList.SelectedItem = keep;
        };

        // Right-click menus (Library and Packs set up their own).
        RightClick.Attach<BinItem>(BinsList, b => new List<MenuEntry?>
        {
            new("↩ Put back", () => b.PutBackCommand.Execute(null)),
            new("🗂 Show in folder", () => Vm.RevealBin(b)),
            null,
            new("Delete permanently…", () => b.DeleteCommand.Execute(null)),
        });
        RightClick.Attach<string>(HistoryList, batch =>
        {
            HistoryList.SelectedItem = batch;
            return new List<MenuEntry?> { new("↩ Undo this batch", UndoPicked, _undoPick != null) };
        });
        RightClick.Attach<LinkItem>(LinksList, l => new List<MenuEntry?>
        {
            new("📚 Show in Library", () => _ = Vm.ShowLinkInLibrary(l)),
            null,
            new("➖ Remove from project…", () => Vm.AskRemoveLink(l)),
        });
    }

    private void UndoPicked()
    {
        if (HistoryList.SelectedItem is not string pick || _undoPick == null) return;
        var t = _undoPick; _undoPick = null; UndoSelected.IsEnabled = false; t.TrySetResult(pick);
    }

    private MainViewModel Vm => (MainViewModel)DataContext!;
    private string _current = "library";

    private void ShowPage(string tag)
    {
        if (!_pages.ContainsKey(tag)) tag = "library";
        var leaving = _current;
        _current = tag;
        // Library and Source are one page (the same browser, filtered differently).
        foreach (var page in _pages.Values.Distinct()) page.IsVisible = page == _pages[tag];
        if (leaving == "history" && tag != "history") { var t = _undoPick; _undoPick = null; t?.TrySetResult(null); }
        if (DataContext is not MainViewModel vm) return;
        if (tag is "library" or "source") vm.SourceMode = tag == "source";
        switch (tag)
        {
            case "history": _ = RefreshHistory(); break;
            case "unity": vm.LoadProjectLinks(); break;
            case "packs": vm.RefreshPackCards(); break;
            case "deletes": vm.RefreshBins(); break;
            case "settings": if (!SettingsPage.HasResult) _ = ShowSettingsPage(); break;
            case "tools":
                vm.RefreshSavedLicences();
                var found = AssetLibrarian.Core.Blender.BlendSplitter.FindBlender(vm.Settings.BlenderPath);
                BlenderState.Text = found != null ? $"Blender: {found}" : "Blender not found. Install it from blender.org, or set its path in Settings.";
                break;
        }
    }

    /// <summary>Moves the sidebar selection (which then shows the page).</summary>
    public async Task CopyText(string text)
    {
        if (Clipboard is { } c) await c.SetTextAsync(text);
    }

    public void Navigate(string tag)
    {
        if (tag == _current) return;
        if (tag == "settings") { Nav.SelectedItem = Nav.SettingsItem; return; }
        var item = Nav.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => i.Tag as string == tag);
        if (item != null) Nav.SelectedItem = item; else ShowPage(tag);
    }

    public async Task<bool> Ask(string title, string message, string yes, string no)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 460 },
            PrimaryButtonText = yes,
            CloseButtonText = no,
            DefaultButton = ContentDialogButton.Primary,
        };
        return await dialog.ShowAsync(this) == ContentDialogResult.Primary;
    }

    public async Task<int> Choose(string title, string message, string first, string? second, string close)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 460 },
            PrimaryButtonText = first,
            SecondaryButtonText = second ?? "",
            IsSecondaryButtonEnabled = second != null,
            CloseButtonText = close,
            DefaultButton = ContentDialogButton.Primary,
        };
        return await dialog.ShowAsync(this) switch
        {
            ContentDialogResult.Primary => 1,
            ContentDialogResult.Secondary => 2,
            _ => 0,
        };
    }

    // ---------- History (undo) ----------

    private async Task RefreshHistory()
    {
        var cmd = Vm.UndoCommand;
        if (cmd.IsRunning) return; // already showing the list and waiting for a pick
        HistoryList.ItemsSource = null;
        HistoryEmpty.IsVisible = true;
        UndoSelected.IsEnabled = false;
        await cmd.ExecuteAsync(null);
        // After an undo, show the (shorter) list again.
        if (_current == "history" && _undoPick == null && HistoryList.ItemsSource != null) await RefreshHistory();
    }

    public Task<string?> PickUndo(List<string> batches)
    {
        Navigate("history");
        _undoPick?.TrySetResult(null);
        _undoPick = new TaskCompletionSource<string?>();
        HistoryList.ItemsSource = batches;
        HistoryEmpty.IsVisible = batches.Count == 0;
        HistoryList.SelectedIndex = batches.Count > 0 ? 0 : -1;
        UndoSelected.IsEnabled = batches.Count > 0;
        return _undoPick.Task;
    }

    // ---------- Result pages ----------

    public Task ShowOrganise(OrganiseViewModel vm)
    {
        // The import preview stays on Import; the tidy-up preview goes to Tidy up.
        var page = _current == "import" ? ImportPage : ToolsPage;
        Navigate(_current == "import" ? "import" : "tools");
        return page.ShowResult(new OrganiseView(), vm);
    }

    public Task ShowDuplicates(DuplicatesViewModel vm) { Navigate("tools"); return ToolsPage.ShowResult(new DuplicatesView(), vm); }
    public Task ShowSmartTags(SmartTagsViewModel vm) { Navigate("tools"); return ToolsPage.ShowResult(new SmartTagsView(), vm); }
    public Task ShowProjectImport(ProjectImportViewModel vm) { Navigate("tools"); return ToolsPage.ShowResult(new ProjectImportView(), vm); }
    public Task ShowDeleteReview(DeleteReviewViewModel vm) { Navigate("deletes"); return DeletesPage.ShowResult(new DeleteReviewView(), vm); }

    public Task ShowSettings(SettingsViewModel vm)
    {
        Navigate("settings");
        _ = ShowSettingsPage(vm);
        return Task.CompletedTask;
    }

    private async Task ShowSettingsPage(SettingsViewModel? vm = null)
    {
        await SettingsPage.ShowResult(new SettingsView(), vm ?? new SettingsViewModel(Vm));
        // Saving closes the page: show it again, fresh, while Settings is still selected.
        if (_current == "settings" && !SettingsPage.HasResult) await ShowSettingsPage();
    }

    public Task ShowLooseImport(LooseImportViewModel vm)
    {
        var done = new TaskCompletionSource();
        vm.CloseRequested += () => { SetupHost.Child = null; SetupHost.IsVisible = false; done.TrySetResult(); };
        SetupHost.Child = new LooseImportView { DataContext = vm };
        SetupHost.IsVisible = true;
        return done.Task;
    }

    public Task ShowAlreadyImported(AlreadyImportedViewModel vm)
    {
        var done = new TaskCompletionSource();
        vm.CloseRequested += () => { SetupHost.Child = null; SetupHost.IsVisible = false; done.TrySetResult(); };
        SetupHost.Child = new AlreadyImportedView { DataContext = vm };
        SetupHost.IsVisible = true;
        return done.Task;
    }

    public Task ShowLinkVariants(LinkVariantsViewModel vm)
    {
        var done = new TaskCompletionSource();
        vm.CloseRequested += () => { SetupHost.Child = null; SetupHost.IsVisible = false; done.TrySetResult(); };
        SetupHost.Child = new LinkVariantsView { DataContext = vm };
        SetupHost.IsVisible = true;
        return done.Task;
    }

    public Task ShowSetup(SetupViewModel vm)
    {
        var done = new TaskCompletionSource();
        vm.CloseRequested += () => { SetupHost.Child = null; SetupHost.IsVisible = false; done.TrySetResult(); };
        SetupHost.Child = new SetupView { DataContext = vm };
        SetupHost.IsVisible = true;
        return done.Task;
    }

    // ---------- Pickers and selection ----------

    public void SelectAssets(HashSet<string> ids, bool revealMissing)
    {
        Navigate(_current == "source" ? "source" : "library");
        LibraryPage.SelectAssets(ids, revealMissing);
    }

    public async Task<string?> PickFolder(string title)
    {
        var res = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return res.FirstOrDefault()?.TryGetLocalPath();
    }

    public async Task<List<string>> PickFiles(string title, string[] patterns)
    {
        var res = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title, AllowMultiple = true,
            FileTypeFilter = new[] { new FilePickerFileType("Archives") { Patterns = patterns }, FilePickerFileTypes.All },
        });
        return res.Select(f => f.TryGetLocalPath()).Where(p => p != null).Select(p => p!).ToList();
    }

    public Task ShowBlendReview(BlendReviewViewModel vm) { Navigate("import"); return ImportPage.ShowResult(new BlendReviewView(), vm); }

    public Task ShowImportReview(ImportReviewViewModel vm) { Navigate("import"); return ImportPage.ShowResult(new ImportReviewView(), vm); }

    public async Task<string?> PickFile(string title, string typeName = "Delete list", params string[] patterns)
    {
        var res = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title, AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType(typeName) { Patterns = patterns.Length > 0 ? patterns : new[] { "*.csv", "*.txt", "*.json" } }, FilePickerFileTypes.All },
        });
        return res.FirstOrDefault()?.TryGetLocalPath();
    }
}
