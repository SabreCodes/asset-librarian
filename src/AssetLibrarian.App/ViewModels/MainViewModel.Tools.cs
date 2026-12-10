using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;

namespace AssetLibrarian.App.ViewModels;

/// <summary>Tools page extras: fixing the Author/ and Vendor/ tags of packs imported before they existed, and tidying duplicate licences.</summary>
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

    // ---------- Duplicate licences in _Licenses ----------

    private List<LicenceDuplicate>? _licencePlan;
    // The library the check was made in: the plan is only applied there, never to a library you switched to since.
    private Catalogue? _licencePlanCatalogue;
    [ObservableProperty] private string _licenceFixText = "";
    [ObservableProperty] private bool _licenceFixReady;

    /// <summary>Shows which licence files are kept more than once, without changing anything.</summary>
    [RelayCommand]
    private async Task PreviewLicenceFix()
    {
        if (!NeedOneLibrary()) return;
        var cat = Catalogue!; var paths = Paths!;
        await RunBusy("Checking licences", async ct =>
        {
            _licencePlan = await Task.Run(() => LicenceDedupe.Plan(cat, paths), ct);
            _licencePlanCatalogue = cat;
            int extras = _licencePlan.Sum(d => d.Extras.Count);
            LicenceFixReady = extras > 0;
            LicenceFixText = extras == 0
                ? "Every licence in _Licenses is there once. Nothing to tidy."
                : $"{_licencePlan.Count} licence(s) are kept more than once: {extras} extra cop{(extras == 1 ? "y" : "ies")}.\n" +
                  "Each pack will point at the copy listed first; the extra copies move to _ToDelete/Duplicate licences (Undo or Put back returns them):\n" +
                  string.Join("\n", _licencePlan.Take(40).Select(d =>
                      $"• Keep {Path.GetFileName(d.Keep)}{(d.Packs > 0 ? $" (used by {d.Packs} imported pack(s))" : "")}, move {d.Extras.Count} cop{(d.Extras.Count == 1 ? "y" : "ies")}: " +
                      string.Join(", ", d.Extras.Take(3).Select(Path.GetFileName)) + (d.Extras.Count > 3 ? $" and {d.Extras.Count - 3} more" : "")))
                  + (_licencePlan.Count > 40 ? $"\n...and {_licencePlan.Count - 40} more." : "");
        });
    }

    [RelayCommand]
    private async Task ApplyLicenceFix()
    {
        if (_licencePlan is not { Count: > 0 } plan || Catalogue == null || Paths == null) return;
        var cat = Catalogue; var paths = Paths;
        if (!ReferenceEquals(cat, _licencePlanCatalogue))
        {
            LicenceFixReady = false; _licencePlan = null; _licencePlanCatalogue = null;
            LicenceFixText = "You changed library since the check. Press Check again to see this library's licences first.";
            Status = LicenceFixText;
            return;
        }
        await RunBusy("Tidying licences", async ct =>
        {
            var r = await Task.Run(() => LicenceDedupe.Apply(plan, cat, paths, DateTime.Now), ct);
            CatalogueStore.Save(paths, cat);
            AfterCatalogueChanged();
            RefreshBins();
            LicenceFixReady = false; _licencePlan = null; _licencePlanCatalogue = null;
            LicenceFixText = $"Done: moved {r.Moved} extra licence cop{(r.Moved == 1 ? "y" : "ies")} to _ToDelete/Duplicate licences and pointed their packs at the one kept copy. Undo puts it all back."
                             + (r.Problems.Count > 0 ? $"\n{r.Problems.Count} problem(s):\n" + string.Join("\n", r.Problems.Take(20).Select(p => "• " + p)) : "");
            Status = LicenceFixText.Split('\n')[0];
        });
    }
}
