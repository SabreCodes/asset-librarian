using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Projects;

namespace AssetLibrarian.App.ViewModels;

/// <summary>One thing a project can use, shown under "Available to this project".</summary>
public sealed record AvailableSourceItem(ProjectSource Source, string Text);

/// <summary>An entry in the "what" picker: the whole library, a vendor, or one pack.</summary>
public sealed record AvailableChoice(string Label, ProjectSource Source)
{
    public override string ToString() => Label;
}

/// <summary>
/// Projects: what a project COULD use. The picks are kept in the app's settings (never in the project folder), nothing is
/// copied for them, and catalogue sync lists them for the project's AI agent with a Sent / Available status per asset.
/// </summary>
public partial class MainViewModel
{
    public ObservableCollection<AvailableSourceItem> ProjectAvailable { get; } = new();
    public ObservableCollection<LibraryEntry> AvailableLibraryChoices { get; } = new();
    public ObservableCollection<AvailableChoice> AvailableWhatChoices { get; } = new();
    [ObservableProperty] private LibraryEntry? _selectedAvailableLibrary;
    [ObservableProperty] private AvailableChoice? _selectedAvailableWhat;
    [ObservableProperty] private string _availableText = "";
    /// <summary>Packs whose terms look non-commercial, no-derivatives, personal-use only or unknown (shown in red).</summary>
    [ObservableProperty] private string _availableWarning = "";
    private int _availableLoad;

    private void LoadProjectAvailable(ProjectEntry? p)
    {
        ProjectAvailable.Clear();
        AvailableLibraryChoices.Clear();
        foreach (var l in Settings.Libraries) AvailableLibraryChoices.Add(l);
        if (SelectedAvailableLibrary == null || !AvailableLibraryChoices.Contains(SelectedAvailableLibrary))
            SelectedAvailableLibrary = AvailableLibraryChoices.FirstOrDefault();
        AvailableWarning = "";
        if (p == null) { AvailableText = ""; return; }
        foreach (var s in p.Available) ProjectAvailable.Add(new AvailableSourceItem(s, ProjectAvailability.Describe(s, LibraryLabel)));
        _ = CountAvailableAsync(p);
    }

    /// <summary>Counts what the picks cover (packs, assets, licence warnings) in the background.</summary>
    private async Task CountAvailableAsync(ProjectEntry p)
    {
        var load = ++_availableLoad;
        if (p.Available.Count == 0)
        {
            AvailableText = "Nothing linked yet. Pick a library, a vendor or a pack below. Nothing is copied into the project: " +
                            "catalogue sync just tells your AI agent what this project could use.";
            return;
        }
        AvailableText = "Counting…";
        string text, warning = "";
        try
        {
            text = await Task.Run(() =>
            {
                var packs = ProjectAvailability.Packs(p, root => LibraryFor(root)?.Catalogue, LibraryLabel);
                int assets = packs.Sum(x => x.Catalogue.Assets.Count(a => a.PackKey.Equals(x.Pack.Key, StringComparison.OrdinalIgnoreCase)));
                var warned = packs.Where(x => x.Warning != null).ToList();
                if (warned.Count > 0)
                    warning = $"⚠ {warned.Count} linked pack(s) have licence terms to check. The AI list shows this warning too:\n" +
                              string.Join("\n", warned.Take(5).Select(x => $"• {x.Pack.Name} ({x.Pack.Licence}): {x.Warning}")) +
                              (warned.Count > 5 ? $"\n• …and {warned.Count - 5} more" : "");
                return $"Can use {packs.Count:N0} pack(s), {assets:N0} asset(s). Catalogue sync lists them for your AI agent, marked Sent or Available. Nothing is copied.";
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            text = "Couldn't read a library: " + e.Message;
        }
        if (load == _availableLoad && SelectedProject == p) { AvailableText = text; AvailableWarning = warning; }
    }

    partial void OnSelectedAvailableLibraryChanged(LibraryEntry? value) => _ = LoadAvailableWhatAsync(value);

    private async Task LoadAvailableWhatAsync(LibraryEntry? lib)
    {
        AvailableWhatChoices.Clear();
        SelectedAvailableWhat = null;
        if (lib == null) return;
        var root = lib.Root;
        var choices = await Task.Run(() =>
        {
            var list = new List<AvailableChoice> { new("The whole library", new ProjectSource { Library = root }) };
            var cat = Directory.Exists(root) ? LibraryFor(root)?.Catalogue : null;
            if (cat == null) return list;
            var name = AssetLibrarian.Core.Preview.NaturalOrder.Instance;
            foreach (var v in cat.Packs.GroupBy(k => k.Vendor, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, name))
                list.Add(new($"Everything by {v.Key} ({v.Count()} pack(s))", new ProjectSource { Library = root, Vendor = v.First().Vendor }));
            foreach (var k in cat.Packs.OrderBy(k => k.Name, name))
                list.Add(new($"Pack: {k.Name} ({k.Vendor})", new ProjectSource { Library = root, PackKey = k.Key, PackName = k.Name }));
            return list;
        });
        if (SelectedAvailableLibrary != lib) return;
        foreach (var c in choices) AvailableWhatChoices.Add(c);
        SelectedAvailableWhat = AvailableWhatChoices.FirstOrDefault();
    }

    [RelayCommand]
    private void AddAvailable()
    {
        var p = SelectedProject;
        if (p == null) { Status = "Add a project first."; return; }
        if (SelectedAvailableWhat?.Source is not { } s) { Status = "Pick a library and what to link first."; return; }
        if (p.Available.Any(x => x.SameAs(s))) { Status = "That's already linked to this project."; return; }
        p.Available.Add(new ProjectSource { Library = s.Library, Vendor = s.Vendor, PackKey = s.PackKey, PackName = s.PackName });
        Settings.Save();
        LoadProjectAvailable(p);
        Status = $"{p.Name} can now use: {ProjectAvailability.Describe(s, LibraryLabel)}. Nothing was copied. Sync the catalogue to tell your AI agent.";
    }

    /// <summary>Unlinks a pick. Only changes the app's settings: no file anywhere is touched.</summary>
    [RelayCommand]
    private void RemoveAvailable(AvailableSourceItem? item)
    {
        var p = SelectedProject;
        if (p == null || item == null) return;
        p.Available.RemoveAll(x => x.SameAs(item.Source));
        Settings.Save();
        LoadProjectAvailable(p);
        Status = $"Unlinked {item.Text} from {p.Name}. No files were touched. The next catalogue sync updates the list.";
    }
}
