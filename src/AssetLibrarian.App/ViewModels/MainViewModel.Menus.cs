using System.Diagnostics;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Projects;

namespace AssetLibrarian.App.ViewModels;

/// <summary>What the right-click menus do that no button already does.</summary>
public partial class MainViewModel
{
    /// <summary>Opens Explorer at a file (selected) or a folder. Elsewhere, opens the folder.</summary>
    public static void Reveal(string fullPath)
    {
        try
        {
            if (File.Exists(fullPath))
            {
                if (OperatingSystem.IsWindows()) Process.Start("explorer.exe", $"/select,\"{fullPath}\"");
                else Process.Start(new ProcessStartInfo(Path.GetDirectoryName(fullPath)!) { UseShellExecute = true });
            }
            else if (Directory.Exists(fullPath)) Process.Start(new ProcessStartInfo(fullPath) { UseShellExecute = true });
        }
        catch (Exception) { }
    }

    /// <summary>Packs page: the pack's folder (or file) in Explorer.</summary>
    public void RevealPack(PackCard card)
    {
        var full = card.View.Paths.Full(card.Info.Key);
        if (!File.Exists(full) && !Directory.Exists(full)) { Status = $"Can't find {card.Info.Key} on disk. Try Scan."; return; }
        Reveal(full);
    }

    /// <summary>Packs page: saves the details typed in the Edit pack details pop-up.</summary>
    public void SavePackDetails(PackCard card, string name, string vendor, string licence, string domain, string notes)
    {
        if (card.View.Catalogue is not { } cat) return;
        var p = card.Info;
        if (name.Trim().Length > 0) p.Name = name.Trim();
        p.Vendor = vendor.Trim(); p.Licence = licence.Trim(); p.Notes = notes;
        if (domain.Length > 0) p.Domain = domain;
        p.UserEdited = true;
        CatalogueStore.Save(card.View.Paths, cat);
        RefreshPacks(); RefreshPackCards();
        Status = $"Saved details for {p.Name}.";
    }

    /// <summary>The full path of an asset, with the path inside its package when it's in one.</summary>
    public static string FullPathOf(AssetItem item)
    {
        var f = item.View?.Paths.Full(item.Record.Path) ?? item.Record.Path;
        return item.Record.InnerPath != null ? f + " › " + item.Record.InnerPath : f;
    }

    /// <summary>Copies the names or paths of the selected assets, one per line.</summary>
    public async Task CopySelection(bool paths)
    {
        var items = Selection.Count > 0 ? Selection.ToList() : Current != null ? new List<AssetItem> { Current } : new();
        if (items.Count == 0 || Ui == null) return;
        await Ui.CopyText(string.Join(Environment.NewLine, items.Select(i => paths ? FullPathOf(i) : i.Record.Name)));
        Status = items.Count == 1 ? $"Copied {(paths ? "the path" : "the name")}." : $"Copied {items.Count} {(paths ? "paths" : "names")}.";
    }

    /// <summary>Delete list: the lot's folder in _ToDelete.</summary>
    public void RevealBin(BinItem b)
    {
        if (b.Folder != null) { Reveal(b.Folder); return; }
        var guess = Path.Combine(b.Library.ToDeleteDir, b.Title);
        Reveal(Directory.Exists(guess) ? guess : b.Library.ToDeleteDir);
    }

    /// <summary>Projects page: shows the linked asset in Library, switching to the library it came from.</summary>
    public async Task ShowLinkInLibrary(LinkItem link)
    {
        var root = link.Link.Library;
        var choice = LibraryChoices.FirstOrDefault(c => c.Entry != null && AppSettings.SamePath(c.Entry.Root, root));
        if (choice == null) { Status = $"{link.Name} comes from a library that isn't in your list any more ({root})."; return; }
        // Show that library on its own: in "all libraries", two libraries can hold an asset with the same id.
        // It opens in the background, so the file is picked once it's open.
        if (Paths == null || !AppSettings.SamePath(Paths.Root, root))
            if (!await OpenLibraryAsync(choice.Entry!.Root)) return;
        var view = _views.FirstOrDefault(v => AppSettings.SamePath(v.Paths.Root, root));
        if (view?.Catalogue?.Assets.Any(a => a.Id == link.Link.AssetId) != true)
        {
            Status = $"{link.Name} isn't in {LibraryEntry.DefaultName(root)} any more (it may have been moved or deleted).";
            return;
        }
        Ui?.Navigate("library");
        Ui?.SelectAssets(new HashSet<string> { link.Link.AssetId }, revealMissing: true);
    }

    /// <summary>Projects page: asks to remove just this asset from the project (the same warning as Remove ticked).</summary>
    public void AskRemoveLink(LinkItem link)
    {
        foreach (var l in ProjectLinks) l.IsChecked = l == link;
        AskRemoveFromProjectCommand.Execute(null);
    }
}
