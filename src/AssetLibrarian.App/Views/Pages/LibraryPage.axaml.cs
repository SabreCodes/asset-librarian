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
        RightClick.Attach<AssetItem>(AssetList, i => MenuFor(AssetList, i));
        RightClick.Attach<PackRow>(AssetList, PackMenuFor);
        // Double-click: a package opens or closes in the list; in tiles it opens in the list view.
        AssetList.DoubleTapped += (_, e) =>
        {
            if (RightClick.ItemAt(e.Source as Visual, AssetList).Item is AssetItem { CanOpen: true } p && e.Source is not Button) Vm.ToggleOpen(p);
        };
        TileList.DoubleTapped += (_, e) =>
        {
            if (RightClick.ItemAt(e.Source as Visual, TileList).Item is AssetItem { Record.Kind: AssetLibrarian.Core.Model.AssetKind.UnityPackage or AssetLibrarian.Core.Model.AssetKind.Archive } p) Vm.OpenInList(p);
        };
        RightClick.Attach<AssetItem>(TileList, i => MenuFor(TileList, i));
    }

    /// <summary>
    /// The right-click menu of a file. Right-clicking a file that isn't selected selects just it (like Explorer);
    /// right-clicking inside the selection keeps it, and the menu acts on all of it.
    /// </summary>
    public IList<MenuEntry?> MenuFor(ListBox list, AssetItem item)
    {
        var vm = Vm;
        if (!list.SelectedItems!.Contains(item))
        {
            _syncingSelection = true;
            list.SelectedItems.Clear();
            list.SelectedItems.Add(item);
            _syncingSelection = false;
            vm.OnSelectionChanged(new[] { item });
        }
        var n = list.SelectedItems.OfType<AssetItem>().Count(); // a Shift+click range can take in pack headings
        var many = n > 1 ? $" ({n})" : "";
        var projects = vm.AddToProjectMenu.Select(p => (MenuEntry?)new MenuEntry(p.Project.Name, () => p.Command.Execute(p.Project))).ToList();
        var single = n == 1;
        return new List<MenuEntry?>
        {
            item.CanOpen && single && !vm.ShowTiles
                ? new MenuEntry(item.IsPackage ? (item.IsOpen ? "▾ Hide what's inside" : "▸ Show what's inside")
                                               : (item.IsOpen ? "▾ Hide its textures" : "▸ Show its textures"), () => vm.ToggleOpen(item)) : null,
            item.IsPackage && item.CanOpen && single && !vm.ShowTiles ? SortInsideMenu(vm, item) : null,
            new("📂 Open", () => vm.OpenExternallyCommand.Execute(null), single),
            new("🗂 Show in folder", () => vm.ShowInExplorerCommand.Execute(null), single),
            null,
            projects.Count > 0
                ? new MenuEntry("🎮 Add to project" + many, null, Children: projects)
                : new MenuEntry("🎮 Add to a project…" + many, () => vm.AddToProjectCommand.Execute(null)),
            new("🔗 Select with related", () => vm.SelectRelatedCommand.Execute(null)),
            item.Record.Kind == AssetLibrarian.Core.Model.AssetKind.Model && single
                ? new MenuEntry("🧩 Link other variations…", () => vm.LinkVariationsCommand.Execute(null)) : null,
            new("🏷 Edit tags" + many, () => { TagsSection.IsExpanded = true; TagsBox.Focus(); TagsBox.SelectAll(); }),
            null,
            new("Copy name" + (n > 1 ? "s" : ""), () => _ = vm.CopySelection(false)),
            new("Copy path" + (n > 1 ? "s" : ""), () => _ = vm.CopySelection(true)),
            null,
            new("🗑 Delete" + many + "…", () => vm.AskDeleteSelectedCommand.Execute(null)),
        };
    }

    /// <summary>The right-click menu of a pack heading.</summary>
    public IList<MenuEntry?> PackMenuFor(PackRow pack) => new List<MenuEntry?>
    {
        new(pack.IsOpen ? "▾ Collapse this pack" : "▸ Expand this pack", () => Vm.TogglePack(pack)),
        pack.Info != null ? new MenuEntry("📦 Show only this pack", () => Vm.ShowOnlyPack(pack)) : null,
        null,
        new("Collapse all packs", () => Vm.CollapseAllPacks()),
        new("Expand all packs", () => Vm.ExpandAllPacks()),
    };

    /// <summary>Sorts just this package's files, whatever the list's Sort by says.</summary>
    private static MenuEntry SortInsideMenu(MainViewModel vm, AssetItem pkg)
    {
        var now = vm.SortInside(pkg);
        var choices = AssetLibrarian.Core.Organising.ListSorting.FileChoices
            .Select((label, i) => (MenuEntry?)new MenuEntry((i == (int)now ? "✓ " : "    ") + label,
                () => vm.SetSortInside(pkg, (AssetLibrarian.Core.Organising.FileSort)i)))
            .Append(null)
            .Append(new MenuEntry("Same as the list", () => vm.SetSortInside(pkg, null)))
            .ToList();
        return new MenuEntry("↕ Sort what's inside", null, Children: choices);
    }

    private MainViewModel Vm => (MainViewModel)DataContext!;

    private void OnListSelection(ListBox source)
    {
        if (_syncingSelection || DataContext is not MainViewModel) return;
        Vm.OnSelectionChanged(source.SelectedItems!.OfType<AssetItem>());
    }

    public void SelectAssets(HashSet<string> ids, bool revealMissing)
    {
        var vm = Vm;
        vm.OpenPacksWith(ids);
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
