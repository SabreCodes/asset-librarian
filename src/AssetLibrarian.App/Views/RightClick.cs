using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace AssetLibrarian.App.Views;

/// <summary>One line of a right-click menu. A null entry in a list is a separator.</summary>
public sealed record MenuEntry(string Header, Action? Run, bool Enabled = true, IReadOnlyList<MenuEntry?>? Children = null);

/// <summary>
/// Right-click menus for lists and card grids. The menu is built when it opens, from the item under the pointer,
/// so it always matches that item, and it is shown as a flyout at the pointer.
/// </summary>
public static class RightClick
{
    /// <summary>The last menu shown (tests and the screenshot tool read it).</summary>
    public static MenuFlyout? LastMenu { get; private set; }

    /// <summary>Told when a menu action fails, so the app shows the error instead of closing.</summary>
    public static event Action<string>? Failed;

    /// <param name="host">The list or panel. Right-clicks on any item inside it open a menu.</param>
    /// <param name="build">Makes the menu for an item (its DataContext). Return null or nothing for no menu.</param>
    public static void Attach<T>(Control host, Func<T, IList<MenuEntry?>?> build) where T : class
    {
        host.ContextRequested += (_, e) =>
        {
            var (item, target) = ItemAt(e.Source as Visual, host);
            if (item is not T t) return;
            var entries = build(t);
            if (entries == null || entries.All(x => x == null)) return;
            Show(target ?? host, entries);
            e.Handled = true;
        };
    }

    /// <summary>Shows a menu at the pointer over <paramref name="target"/>.</summary>
    public static MenuFlyout Show(Control target, IList<MenuEntry?> entries)
    {
        var flyout = new MenuFlyout { Placement = PlacementMode.Pointer };
        foreach (var x in Items(entries)) flyout.Items.Add(x);
        LastMenu = flyout;
        flyout.ShowAt(target, true);
        return flyout;
    }

    /// <summary>The menu items for some entries (separators where an entry is null, never two in a row or at the ends).</summary>
    public static List<Control> Items(IEnumerable<MenuEntry?> entries)
    {
        var list = new List<Control>();
        foreach (var x in entries)
        {
            if (x == null) { if (list.Count > 0 && list[^1] is not Separator) list.Add(new Separator()); continue; }
            var mi = new MenuItem { Header = x.Header, IsEnabled = x.Enabled };
            if (x.Children is { Count: > 0 } kids) foreach (var k in Items(kids)) mi.Items.Add(k);
            else if (x.Run is { } run) mi.Click += (_, _) => Safely(x.Header, run);
            list.Add(mi);
        }
        if (list.Count > 0 && list[^1] is Separator) list.RemoveAt(list.Count - 1);
        return list;
    }

    /// <summary>Runs a menu action. A failure is reported, never allowed to close the app.</summary>
    public static void Safely(string header, Action run)
    {
        try { run(); }
        catch (Exception ex) { Failed?.Invoke($"{header.TrimEnd('…').Trim()} didn't work: {ex.Message}"); }
    }

    /// <summary>The data item under the pointer: the nearest element inside the host whose DataContext differs from the host's.</summary>
    public static (object? Item, Control? Target) ItemAt(Visual? source, Control host)
    {
        for (var v = source; v != null && v != host; v = v.GetVisualParent())
            if (v is Control c && c.DataContext != null && !ReferenceEquals(c.DataContext, host.DataContext))
            {
                // Climb to the outermost element with the same item, so the whole row is the target.
                var top = c;
                for (var p = c.GetVisualParent(); p is Control pc && p != host && ReferenceEquals(pc.DataContext, c.DataContext); p = p.GetVisualParent()) top = pc;
                return (c.DataContext, top);
            }
        return (null, null);
    }
}
