using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetLibrarian.Core.Export;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using AssetLibrarian.Core.Projects;

namespace AssetLibrarian.App.ViewModels;

/// <summary>
/// Delete from Library and Packs, like a recycle bin: first the files move to _ToDelete (Put back undoes it),
/// then "Delete permanently" on the Delete list page removes them for good after a confirm.
/// </summary>
public partial class MainViewModel
{
    [ObservableProperty] private bool _deletePending;
    [ObservableProperty] private string _deleteText = "";
    [ObservableProperty] private string _deleteProjectsText = "";
    [ObservableProperty] private bool _deleteAlsoFromProjects = true;
    [ObservableProperty] private bool _deleteInProjects;
    private List<(LibraryView View, DeletePlan Plan)>? _deletePlans;
    private List<(ProjectEntry Project, ProjectManifest Manifest, List<ProjectLink> Links)> _deleteLinks = new();

    /// <summary>Library page: delete the selected assets (and the textures only they use).</summary>
    [RelayCommand]
    private void AskDeleteSelected()
    {
        var chosen = Selection.Where(s => s.View != null).ToList();
        if (chosen.Count == 0) { Status = "Select the assets to delete first."; return; }
        var plans = chosen.GroupBy(s => s.View!).Select(g => (g.Key, LibraryDelete.PlanAssets(g.Select(i => i.Record), g.Key.Catalogue!, g.Key.Groups))).ToList();
        AskDelete(plans, chosen.Count == 1 ? chosen[0].Record.Name : $"{chosen.Count} assets");
    }

    /// <summary>Packs page: delete a whole pack.</summary>
    [RelayCommand]
    private void AskDeletePack(PackCard? card)
    {
        if (card?.View.Catalogue == null) return;
        AskDelete(new() { (card.View, LibraryDelete.PlanPack(card.Info, card.View.Catalogue)) }, $"the pack \"{card.Info.Name}\"");
    }

    /// <summary>Packs page: delete several picked packs. One confirm lists them all; one Undo (Put back) per library brings them all back.</summary>
    internal void AskDeletePacks(IReadOnlyList<PackCard> cards)
    {
        var picked = cards.Where(c => c.View.Catalogue != null).ToList();
        if (picked.Count == 0) return;
        if (picked.Count == 1) { AskDeletePack(picked[0]); return; }
        var plans = picked.GroupBy(c => c.View).Select(g => (g.Key, LibraryDelete.Combine(g.Select(c => LibraryDelete.PlanPack(c.Info, g.Key.Catalogue!)), $"Delete {g.Count()} packs"))).ToList();
        var names = picked.Select(c => $"\"{c.Info.Name}\"").ToList();
        AskDelete(plans, $"{picked.Count} packs ({string.Join(", ", names)})");
    }

    private void AskDelete(List<(LibraryView View, DeletePlan Plan)> plans, string what)
    {
        int files = plans.Sum(p => p.Plan.Files.Count);
        if (files == 0) { Status = plans.Any(p => p.Plan.Skipped.Count > 0) ? "Those are inside a Unity package or zip: delete the package itself instead." : "Nothing to delete."; return; }
        long bytes = plans.Sum(p => p.Plan.Bytes);
        int shared = plans.Sum(p => p.Plan.KeptShared.Count), skipped = plans.Sum(p => p.Plan.Skipped.Count);
        DeleteText = $"Delete {what}? {files:N0} file(s), {CatalogueExporter.Bytes(bytes)}, move to _ToDelete. " +
                     "Nothing is gone yet: Put back on the Delete list page (or Undo) brings them back, and \"Delete permanently\" there removes them for good." +
                     (shared > 0 ? $" {shared} texture(s) stay because another model uses them." : "") +
                     (skipped > 0 ? $" {skipped} item(s) inside a Unity package or zip stay (delete the package itself)." : "");
        // Is any of it in a game project?
        _deleteLinks = new();
        var ids = plans.SelectMany(p => p.Plan.Ids).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var paths = plans.SelectMany(p => p.Plan.Files).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var pr in Settings.Projects.Where(p => p.UnityPath != null && Directory.Exists(p.UnityPath)))
        {
            ProjectManifest m;
            try { m = ProjectSync.Load(pr.UnityPath!); } catch (Exception) { continue; }
            // A whole pack sent in one go only counts when the whole pack is being deleted (every file it copied came from a
            // deleted asset); deleting one file of the pack leaves the project's copies alone.
            var hit = m.Links.Where(l => !l.IsImport).Where(l => l.IsPack
                ? l.Copies.Any(c => c.SourceId != null) && l.Copies.Where(c => c.SourceId != null).All(c => ids.Contains(c.SourceId!))
                : ids.Contains(l.AssetId) || paths.Contains(l.AssetPath)).ToList();
            if (hit.Count > 0) _deleteLinks.Add((pr, m, hit));
        }
        DeleteInProjects = _deleteLinks.Count > 0;
        DeleteProjectsText = DeleteInProjects
            ? "⚠ In use in " + string.Join(", ", _deleteLinks.Select(x => $"{x.Project.Name} ({x.Links.Count})")) + ". Also take the app's copies out of those projects (they go to _ToDelete too)?"
            : "";
        _deletePlans = plans;
        DeletePending = true;
    }

    [RelayCommand] private void CancelDelete() { DeletePending = false; _deletePlans = null; }

    [RelayCommand]
    private async Task ConfirmDelete()
    {
        if (_deletePlans is not { } plans) return;
        var links = DeleteInProjects && DeleteAlsoFromProjects ? _deleteLinks : new();
        DeletePending = false; _deletePlans = null;
        int moved = 0; var failures = new List<MoveFailure>(); var projectNotes = new List<string>();
        await RunBusy("Moving to _ToDelete", async ct =>
        {
            foreach (var (pr, m, hit) in links)
            {
                var lib = plans[0].View.Paths;
                var rplan = ProjectSync.PlanRemoval(pr.UnityPath!, m, hit);
                var (n, _, problems) = await Task.Run(() => ProjectSync.Remove(pr.UnityPath!, m, rplan, lib, pr.App), ct);
                projectNotes.Add($"{n} file(s) out of {pr.Name}" + (problems.Count > 0 ? $" ({problems.Count} problem(s))" : ""));
            }
            foreach (var (view, plan) in plans)
            {
                var (n, fails, _) = await Task.Run(() => LibraryDelete.Move(plan, view.Catalogue!, view.Paths, DateTime.Now), ct);
                moved += n; failures.AddRange(fails);
                await Task.Run(() => CatalogueStore.Save(view.Paths, view.Catalogue!), ct);
                view.Rebuild();
            }
        });
        RefreshPacks(filter: false); ApplyFilter(); RefreshPackCards();
        Status = $"Moved {moved:N0} file(s) to _ToDelete. Put back on the Delete list page brings them back." +
                 (projectNotes.Count > 0 ? " Projects: " + string.Join("; ", projectNotes) + "." : "") +
                 (failures.Count > 0 ? $" {failures.Count} couldn't move (first: {failures[0].From}: {failures[0].Reason})." : "");
    }
}
