using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetLibrarian.Core.Import;

namespace AssetLibrarian.App.ViewModels;

/// <summary>One pack on the "already imported" pop-up, with its own choice.</summary>
public partial class AlreadyImportedRow : ObservableObject
{
    public AlreadyImportedRow(string label, PackReview review, DuplicateMatch match)
    {
        Label = label; Review = review; Match = match;
    }
    public string Label { get; }
    public PackReview Review { get; }
    public DuplicateMatch Match { get; }
    public string Reason => Match.Reason;
    public string Earlier => AlreadyImported.Describe(Match.Earlier);
    public IReadOnlyList<string> Choices => AlreadyImportedViewModel.ChoiceLabels;
    [ObservableProperty] private string _choice = AlreadyImportedViewModel.ChoiceLabels[0]; // Skip: nothing doubles up by accident
    public DuplicateChoice Picked => AlreadyImportedViewModel.ToChoice(Choice);
}

/// <summary>
/// Shown before the import review when packs being imported were imported before: one list, a choice per pack
/// (Skip, Overwrite, Make a copy) and "Set all to". Nothing on disk changes here.
/// </summary>
public partial class AlreadyImportedViewModel : DialogBase
{
    public static readonly string[] ChoiceLabels = { "Skip", "Overwrite", "Make a copy" };
    public static DuplicateChoice ToChoice(string label) => Array.IndexOf(ChoiceLabels, label) switch
    {
        1 => DuplicateChoice.Overwrite,
        2 => DuplicateChoice.MakeCopy,
        _ => DuplicateChoice.Skip,
    };

    public AlreadyImportedViewModel(List<AlreadyImportedRow> rows, int total)
    {
        Rows = rows;
        Intro = rows.Count == 1
            ? (total == 1 ? "This pack was imported before." : $"1 of the {total} packs was imported before.")
              + " Choose what to do with it. Nothing has changed yet."
            : $"{rows.Count} of the {total} packs were imported before. Choose one thing for all of them, or pick for each pack. Nothing has changed yet.";
    }

    public List<AlreadyImportedRow> Rows { get; }
    public string Intro { get; }
    public IReadOnlyList<string> Choices => ChoiceLabels;
    public bool ShowSetAll => Rows.Count > 1;

    /// <summary>"Set all to": changes every row at once (each row can still be changed after).</summary>
    [ObservableProperty] private string? _setAll;
    partial void OnSetAllChanged(string? value)
    {
        if (value == null) return;
        foreach (var r in Rows) r.Choice = value;
    }

    public string Explain =>
        "Skip: leave this pack out; the one in your library stays as it is.\n" +
        "Overwrite: the old pack's files move to the hidden _ToDelete folder (nothing is deleted for good), then the new one is imported in its place. " +
        "To go back: delete the new pack, then Put back the old one on the Delete list page.\n" +
        "Make a copy: import it next to the old one, in a folder ending in (2).\n" +
        "Overwrite and Make a copy fill in the old pack's author, tags and licence. You still tick to confirm the licence.";

    /// <summary>True once Continue was clicked; false when the import was cancelled.</summary>
    public bool Confirmed { get; private set; }

    [RelayCommand]
    private void Continue() { Confirmed = true; Close(); }
}
