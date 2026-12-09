using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;

namespace AssetLibrarian.App.ViewModels;

/// <summary>Tools page extras: fixing the Author/ and Vendor/ tags of packs imported before they existed.</summary>
public partial class MainViewModel
{
    private List<CreditTagChange>? _creditChanges;
    [ObservableProperty] private string _creditFixText = "";
    [ObservableProperty] private bool _creditFixReady;

    /// <summary>Shows what would change, without changing anything.</summary>
    [RelayCommand]
    private void PreviewCreditFix()
    {
        if (!NeedOneLibrary()) return;
        _creditChanges = CreditTagFix.Plan(Catalogue!);
        CreditFixReady = _creditChanges.Count > 0;
        CreditFixText = _creditChanges.Count == 0
            ? "Every imported pack already has the right Author/ and Vendor/ tags. Nothing to change."
            : $"{_creditChanges.Count} pack(s) would change (only tags, no files move):\n" + string.Join("\n", _creditChanges.Take(40).Select(c =>
                $"• {c.Pack.Name} ({c.Files} files): " +
                (c.Removed.Count > 0 ? "remove " + string.Join(", ", c.Removed) : "") +
                (c.Removed.Count > 0 && c.Added.Count > 0 ? "; " : "") +
                (c.Added.Count > 0 ? "add " + string.Join(", ", c.Added) : "")))
              + (_creditChanges.Count > 40 ? $"\n...and {_creditChanges.Count - 40} more." : "");
    }

    [RelayCommand]
    private void ApplyCreditFix()
    {
        if (_creditChanges is not { Count: > 0 } list || Catalogue == null || Paths == null) return;
        int files = CreditTagFix.Apply(Catalogue, list);
        CatalogueStore.Save(Paths, Catalogue);
        ApplyFilter();
        CreditFixReady = false; _creditChanges = null;
        CreditFixText = $"Done: {list.Count} pack(s) and {files} file(s) now have Author/ and Vendor/ tags.";
        Status = CreditFixText;
    }
}
