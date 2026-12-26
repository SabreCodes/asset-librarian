using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AssetLibrarian.App.ViewModels;

/// <summary>The Library list's rows: files under pack headings that collapse.</summary>
public partial class MainViewModel
{
    /// <summary>What the list shows: pack headings (<see cref="PackRow"/>) and files (<see cref="AssetItem"/>).
    /// <see cref="Assets"/> always holds the same files without the headings.</summary>
    public BulkCollection<object> Rows { get; } = new();

    /// <summary>True when the list has pack headings (not in tiles, and not when it shows one picked pack).</summary>
    [ObservableProperty] private bool _hasPackRows;

    /// <summary>Packs opened by hand since the app started. They stay open even when the list is too long to open them all.</summary>
    private readonly HashSet<string> _expandedPacks = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Packs opened or collapsed during a search, or while several packs are open together. Those lists start with
    /// every pack open, so a match never hides in a collapsed pack, and leave the remembered choices alone.</summary>
    private readonly Dictionary<string, bool> _temporaryPackChoice = new(StringComparer.OrdinalIgnoreCase);
    private bool PackChoicesAreTemporary => !string.IsNullOrWhiteSpace(SearchText) || _openPacks != null;

    /// <summary>The open (true) and collapsed (false) packs for the list as it is now.</summary>
    private Dictionary<string, bool> PackChoices()
    {
        if (PackChoicesAreTemporary) return new(_temporaryPackChoice, StringComparer.OrdinalIgnoreCase);
        var d = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in _expandedPacks) d[k] = true;
        foreach (var k in Settings.CollapsedPacks) d[k] = false;
        return d;
    }

    private void RememberPack(string key, bool open)
    {
        if (PackChoicesAreTemporary) { _temporaryPackChoice[key] = open; return; }
        if (open) { _expandedPacks.Add(key); Settings.CollapsedPacks.Remove(key); }
        else { _expandedPacks.Remove(key); Settings.CollapsedPacks.Add(key); }
    }

    private void SavePackChoices() { if (!PackChoicesAreTemporary) Settings.Save(); }

    /// <summary>Shows or hides a pack's files, in place.</summary>
    [RelayCommand]
    public void TogglePack(PackRow? row)
    {
        if (row == null) return;
        var at = Rows.IndexOf(row);
        if (at < 0) return;
        row.IsOpen = !row.IsOpen;
        RememberPack(row.Group.Key, row.IsOpen);
        if (row.IsOpen) InsertRows(at + 1, ItemsOf(row, _packageChoice, _packageSort));
        else
        {
            int n = 0;
            while (at + 1 + n < Rows.Count && Rows[at + 1 + n] is AssetItem) n++;
            RemoveRows(at + 1, n);
        }
        SavePackChoices();
    }

    [RelayCommand]
    public void CollapseAllPacks()
    {
        foreach (var p in Rows.OfType<PackRow>().ToList()) RememberPack(p.Group.Key, false);
        SavePackChoices();
        ApplyFilter();
    }

    [RelayCommand]
    public void ExpandAllPacks()
    {
        // Back to "starts open", not "opened by hand": a very big library still only opens what the list can take.
        foreach (var p in Rows.OfType<PackRow>().ToList())
        {
            _temporaryPackChoice.Remove(p.Group.Key);
            if (PackChoicesAreTemporary) continue;
            _expandedPacks.Remove(p.Group.Key);
            Settings.CollapsedPacks.Remove(p.Group.Key);
        }
        SavePackChoices();
        ApplyFilter();
    }

    /// <summary>Right-click > Show only this pack: the same as picking it in the pack menu.</summary>
    public void ShowOnlyPack(PackRow row)
    {
        if (PackFilter.Length > 0) PackFilter = "";
        if (Packs.FirstOrDefault(p => p.Info != null && p.Info == row.Info && p.View == row.View) is { } item) SelectedPack = item;
    }

    /// <summary>Opens the collapsed packs that hold any of these files, so they can be selected.</summary>
    public void OpenPacksWith(IReadOnlySet<string> ids)
    {
        foreach (var p in Rows.OfType<PackRow>().Where(p => !p.IsOpen && p.Group.Files.Any(f => ids.Contains(f.Record.Id))).ToList()) TogglePack(p);
    }

    private void ReplaceRows(IReadOnlyList<object> rows)
    {
        Assets.ReplaceAll(rows.OfType<AssetItem>());
        Rows.ReplaceAll(rows);
        HasPackRows = rows.Any(r => r is PackRow);
    }

    private int AssetIndex(int row) => Rows.Take(row).Count(r => r is AssetItem);

    private void InsertRows(int at, IReadOnlyList<AssetItem> items)
    {
        Assets.InsertRange(AssetIndex(at), items);
        Rows.InsertRange(at, items);
    }

    /// <summary>Removes file rows (never a heading).</summary>
    private void RemoveRows(int at, int count)
    {
        Assets.RemoveRange(AssetIndex(at), count);
        Rows.RemoveRange(at, count);
    }
}
