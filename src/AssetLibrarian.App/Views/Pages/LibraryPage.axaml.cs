using Avalonia;
using Avalonia.Controls;
using AssetLibrarian.App.ViewModels;

namespace AssetLibrarian.App.Views.Pages;

/// <summary>Browse, search and preview: the file list/tiles, the preview pane, and row selection.</summary>
public partial class LibraryPage : UserControl
{
    private bool _syncingSelection;

    public LibraryPage()
    {
        InitializeComponent();
        AssetList.SelectionChanged += (_, _) => OnListSelection(AssetList);
        // The Delete key asks to delete the selection (it only moves files to _ToDelete, after a confirm).
        KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Delete && DataContext is MainViewModel vm && e.Source is not TextBox) { vm.AskDeleteSelectedCommand.Execute(null); e.Handled = true; }
        };
        TileList.SelectionChanged += (_, _) => OnListSelection(TileList);
        TileList.ContainerPrepared += (_, e) =>
        {
            if (e.Container.DataContext is AssetItem item && DataContext is MainViewModel vm) _ = vm.RequestThumbnail(item);
        };
    }

    private MainViewModel Vm => (MainViewModel)DataContext!;

    private void OnListSelection(ListBox source)
    {
        if (_syncingSelection || DataContext is not MainViewModel) return;
        Vm.OnSelectionChanged(source.SelectedItems!.Cast<AssetItem>());
    }

    public void SelectAssets(HashSet<string> ids, bool revealMissing)
    {
        var vm = Vm;
        var visible = vm.Assets.Where(a => ids.Contains(a.Record.Id)).ToList();
        if (revealMissing && visible.Count < ids.Count)
        {
            vm.ShowOnly(ids);
            visible = vm.Assets.ToList();
        }
        var list = vm.ShowTiles ? TileList : AssetList;
        _syncingSelection = true;
        list.SelectedItems!.Clear();
        foreach (var v in visible) list.SelectedItems.Add(v);
        _syncingSelection = false;
        vm.OnSelectionChanged(visible);
    }
}
