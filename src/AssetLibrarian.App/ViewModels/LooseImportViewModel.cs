using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetLibrarian.Core.Model;

namespace AssetLibrarian.App.ViewModels;

/// <summary>An imported pack you can add picked files to.</summary>
public sealed record PackChoice(ImportedPack Pack)
{
    public override string ToString() => $"{Pack.Name}  ·  {Pack.Vendor}  ·  {Pack.Files.Count} files";
}

/// <summary>
/// Single files picked for import (not archives): one new pack, one pack per file, or added to a pack you already have.
/// </summary>
public partial class LooseImportViewModel : DialogBase
{
    public LooseImportViewModel(IReadOnlyList<string> files, IEnumerable<ImportedPack> packs, string suggestedName)
    {
        Files = files;
        Intro = $"You picked {files.Count} single file(s) ({string.Join(", ", files.Take(4).Select(Path.GetFileName))}{(files.Count > 4 ? "..." : "")}). How should they go in?";
        // Only packs with their own folder: one that holds just Unity packages has nowhere for single files to go.
        Packs = packs.Where(AssetLibrarian.Core.Import.LooseFiles.CanAddTo).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Select(p => new PackChoice(p)).ToList();
        HasPacks = Packs.Count > 0;
        _packName = suggestedName;
    }

    public IReadOnlyList<string> Files { get; }
    public string Intro { get; }
    public List<PackChoice> Packs { get; }
    public bool HasPacks { get; }
    [ObservableProperty] private bool _onePack = true;
    [ObservableProperty] private bool _manyPacks;
    [ObservableProperty] private bool _existingPack;
    [ObservableProperty] private string _packName;
    [ObservableProperty] private PackChoice? _chosenPack;
    partial void OnChosenPackChanged(PackChoice? value) { if (value != null) ExistingPack = true; }

    /// <summary>"one", "many", "existing", or null when cancelled.</summary>
    public string? Outcome { get; private set; }

    [RelayCommand]
    private void Continue()
    {
        if (ExistingPack && ChosenPack == null) return;
        Outcome = ExistingPack ? "existing" : ManyPacks ? "many" : "one";
        Close();
    }
}
