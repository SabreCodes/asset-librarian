using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetLibrarian.Core.Export;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Projects;

namespace AssetLibrarian.App.ViewModels;

/// <summary>A project the list names, and which of the app's projects it means.</summary>
public partial class ImportProjectRow : ObservableObject
{
    private readonly Action _changed;
    public ImportProjectRow(ImportListProject wanted, IReadOnlyList<ProjectEntry> choices, Action changed)
    {
        Wanted = wanted; Choices = choices; _changed = changed;
        _selected = ProjectImportList.Match(wanted, choices);
        Matched = _selected != null;
    }
    public ImportListProject Wanted { get; }
    public IReadOnlyList<ProjectEntry> Choices { get; }
    public bool Matched { get; }
    public string Label => Wanted.Name.Length > 0 ? $"\"{Wanted.Name}\" goes to" : "Send to";
    [ObservableProperty] private ProjectEntry? _selected;
    [ObservableProperty] private string _where = "";
    partial void OnSelectedChanged(ProjectEntry? value) => _changed();
}

public partial class ImportGroupRow : ObservableObject
{
    private readonly Action _changed;
    public ImportGroupRow(ImportListGroup g, int files, Action changed) { Group = g; Files = files; _changed = changed; _include = g.Enabled; }
    public ImportListGroup Group { get; }
    public int Files { get; }
    public string Name => $"{(string.IsNullOrWhiteSpace(Group.Name) ? Group.Id : Group.Name)} ({Files:N0})";
    public string? About => Group.About;
    [ObservableProperty] private bool _include;
    partial void OnIncludeChanged(bool value) => _changed();
}

public partial class ImportSourceRow : ObservableObject
{
    private readonly Action _changed;
    public ImportSourceRow(ImportListSource s, ImportSourceCheck check, Action changed) { Source = s; Check = check; _changed = changed; }
    public ImportListSource Source { get; }
    public ImportSourceCheck Check { get; }
    public string Name => Source.Name;
    public string LicenceText => (Check.Licence.State switch { ImportLicenceState.Known => "✓ ", ImportLicenceState.Restricted => "⛔ ", _ => "⚠ " }) + Check.Licence.Text;
    public bool IsKnown => Check.Licence.State == ImportLicenceState.Known;
    public bool IsRestricted => Check.Licence.State == ImportLicenceState.Restricted;
    public bool IsUnconfirmed => Check.Licence.State == ImportLicenceState.NotConfirmed;
    public string? Missing => Check.Missing;
    [ObservableProperty] private bool _include = true;
    [ObservableProperty] private string _count = "";
    /// <summary>False when none of its files are in a ticked group.</summary>
    [ObservableProperty] private bool _used = true;
    partial void OnIncludeChanged(bool value) => _changed();
}

/// <summary>
/// The check page for a JSON list of files (Tools): which project, which groups, and every source with its licence. Nothing is written
/// until Send.
/// </summary>
public partial class ProjectImportViewModel : DialogBase
{
    private readonly MainViewModel _main;
    private readonly ProjectImportList _list;
    private readonly string _fileName;
    private bool _quiet;

    public ProjectImportViewModel(MainViewModel main, ProjectImportList list, string fileName, string archiveRoot,
        IReadOnlyDictionary<ImportListSource, ImportSourceCheck> checks)
    {
        _main = main; _list = list; _fileName = fileName; ArchiveRoot = archiveRoot;
        var unity = main.ProjectChoices.Where(p => p.App == ProjectApp.Unity).ToList();
        var wanted = list.AllProjects.Count > 0 ? list.AllProjects : new[] { new ImportListProject() };
        Projects = wanted.Select(p => new ImportProjectRow(p, unity, Refresh)).ToList();
        Groups = list.Groups.Select(g => new ImportGroupRow(g, list.Sources.Sum(s => s.Files.Count(f => f.Groups?.Contains(g.Id, StringComparer.OrdinalIgnoreCase) == true)), Refresh)).ToList();
        // What needs a look comes first.
        Sources = list.Sources.Select(s => new ImportSourceRow(s, checks[s], Refresh))
            .OrderBy(r => r.IsRestricted ? 0 : r.Missing != null ? 1 : r.IsUnconfirmed ? 2 : 3).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var needed = wanted.SelectMany(p => p.UnityPackagesNeeded ?? new()).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
        Needed = needed.Count == 0 ? "" : "The list says the project needs these Unity packages (add them in Unity's Package Manager if they're missing): " + string.Join(", ", needed) + ".";
        ListProblems = list.Problems.Count == 0 ? "" : $"{list.Problems.Count:N0} entr{(list.Problems.Count == 1 ? "y" : "ies")} in the list can't be used:\n" + Lines(list.Problems, 20);
        Refresh();
    }

    public string Title => $"Send files from {_fileName}";
    public string ArchiveRoot { get; }
    public string Needed { get; }
    public string ListProblems { get; }
    public List<ImportProjectRow> Projects { get; }
    public List<ImportGroupRow> Groups { get; }
    public List<ImportSourceRow> Sources { get; }
    public bool HasGroups => Groups.Count > 0;

    [ObservableProperty] private string _summary = "";
    /// <summary>Red: restricted terms, files that can't be sent. Amber (<see cref="Caution"/>): licences nobody confirmed.</summary>
    [ObservableProperty] private string _warning = "";
    [ObservableProperty] private string _caution = "";
    [ObservableProperty] private string _sendText = "Send";
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(SendCommand))] private bool _canSend;
    [ObservableProperty] private string _result = "";
    [ObservableProperty] private bool _hasDetails;
    private string _details = "";

    private HashSet<string> TickedGroups => Groups.Where(g => g.Include).Select(g => g.Group.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

    internal void Refresh()
    {
        if (_quiet || Sources == null) return;
        var groups = TickedGroups;
        int files = 0, restricted = 0, unsure = 0, missing = 0; long bytes = 0; bool unmeasured = false;
        foreach (var r in Sources)
        {
            var picked = r.Source.Files.Where(f => ProjectImportList.IsSelected(f, groups)).ToList();
            r.Used = picked.Count > 0;
            var size = picked.Sum(f => f.Size ?? 0);
            r.Count = picked.Count == 0 ? "nothing in the ticked groups" : $"{picked.Count:N0} file(s), {CatalogueExporter.Bytes(size)}{(picked.Any(f => f.Size == null) ? " or more" : "")}";
            if (!r.Include || picked.Count == 0) continue;
            files += picked.Count; bytes += size; unmeasured |= picked.Any(f => f.Size == null);
            if (r.IsRestricted) restricted++; else if (r.IsUnconfirmed) unsure++;
            if (r.Missing != null) missing++;
        }
        foreach (var p in Projects) p.Where = p.Selected?.UnityPath ?? (p.Choices.Count == 0 ? "No Unity project is set up yet: add it on the Projects page, then open the list again."
            : "No project with this name is set up. Pick one, or add it on the Projects page and open the list again.");
        var targets = Projects.Select(p => p.Selected).OfType<ProjectEntry>().Distinct().ToList();
        Summary = $"{files:N0} file(s), {CatalogueExporter.Bytes(bytes)}{(unmeasured ? " or more" : "")}. Files the project already has are kept as they are, never overwritten. The archives are only read.";
        var warn = new List<string>();
        if (restricted > 0) warn.Add($"{restricted:N0} source(s) have terms that may not allow a game you sell.");
        Caution = unsure > 0 ? $"⚠ {unsure:N0} source(s) have no confirmed licence. You can still send them, but check the terms before you ship anything with them." : "";
        if (missing > 0) warn.Add($"{missing:N0} source(s) can't be found or read. Their files will be skipped and listed.");
        foreach (var t in targets)
            if (ProjectImporter.FreeSpace(t.UnityPath!) is { } free && free < bytes)
                warn.Add($"{t.Name}'s drive has {CatalogueExporter.Bytes(free)} free, which may not be enough.");
        Warning = string.Join("\n", warn.Select(w => "⚠ " + w));
        CanSend = files > 0 && targets.Count > 0 && Projects.All(p => p.Selected != null) && !_main.IsBusy;
        SendText = targets.Count == 0 ? "Pick a project first" : $"Send to {string.Join(" and ", targets.Select(t => t.Name))}";
    }

    private void SetAll(Action change) { _quiet = true; change(); _quiet = false; Refresh(); }
    [RelayCommand] private void TickSources() => SetAll(() => Sources.ForEach(s => s.Include = true));
    /// <summary>Leaves only the sources whose licence was confirmed at import.</summary>
    [RelayCommand] private void TickKnown() => SetAll(() => Sources.ForEach(s => s.Include = s.IsKnown));

    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task Send()
    {
        var targets = Projects.Select(p => p.Selected).OfType<ProjectEntry>().Distinct().ToList();
        var licences = Sources.ToDictionary(r => r.Source, r => r.Check.Licence.Text);
        CanSend = false; Result = "Sending. You can cancel at the bottom of the window: files already sent stay, and sending the list again carries on.";
        HasDetails = false;
        var (text, details) = await _main.SendImportList(_list, ArchiveRoot, targets, TickedGroups,
            Sources.Where(s => s.Include).Select(s => s.Source).ToHashSet(), s => licences[s]);
        Refresh();
        Result = text; _details = details; HasDetails = details.Length > 0;
    }

    [RelayCommand]
    private async Task CopyDetails()
    {
        if (_main.Ui != null) await _main.Ui.CopyText(_details);
        _main.Status = "Copied the full list of problems and notes.";
    }

    internal static string Lines(IReadOnlyList<string> items, int max) =>
        string.Join("\n", items.Take(max).Select(x => "• " + x)) + (items.Count > max ? $"\n...and {items.Count - max:N0} more." : "");
}

/// <summary>Tools > Send files from a list: opens a JSON list, checks it, and sends its files from the original archives to a Unity project.</summary>
public partial class MainViewModel
{
    [RelayCommand]
    private async Task OpenImportList()
    {
        if (Ui == null) return;
        if (IsBusy) { Status = "Wait for the current job to finish (or cancel it) first."; return; }
        var file = await Ui.PickFile("Choose a project import list (.json)", "Project import list", "*.json");
        if (file != null) await OpenImportListFile(file);
    }

    internal async Task OpenImportListFile(string file)
    {
        ProjectImportList list;
        try { list = await Task.Run(() => ProjectImportList.Load(file)); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { Status = $"Can't use {Path.GetFileName(file)}: {e.Message}"; return; }
        if (list.Sources.Count == 0) { Status = $"{Path.GetFileName(file)} has no files the app can send." + (list.Problems.Count > 0 ? " First problem: " + list.Problems[0] : ""); return; }
        var root = list.ArchiveRoot;
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root) || !Directory.Exists(root))
        {
            Status = $"Can't find the list's archive folder ({root}). Pick the folder the archives are in.";
            root = await Ui!.PickFolder("Choose the folder your original archives are in");
            if (root == null) return;
        }
        ProjectImportViewModel? vm = null;
        await RunBusy("Checking the list", async ct =>
        {
            var roots = Settings.Libraries.Select(l => l.Root).Where(Directory.Exists).ToList();
            var libs = new List<(LibraryPaths, Catalogue)>();
            foreach (var r in roots) if (await Task.Run(() => LibraryFor(r), ct) is { Catalogue: { } cat } v) libs.Add((v.Paths, cat));
            var progress = MakeProgress();
            var checks = await Task.Run(() =>
            {
                var cache = new Dictionary<string, IReadOnlyList<ImportLicences.TextFile>>(StringComparer.OrdinalIgnoreCase);
                var found = new Dictionary<ImportListSource, ImportSourceCheck>();
                foreach (var s in list.Sources)
                {
                    ct.ThrowIfCancellationRequested();
                    progress.Report(new Core.Scanning.ScanProgress("Checking licences", found.Count, list.Sources.Count, s.Name));
                    found[s] = ImportLicences.Check(s, root, libs, cache);
                }
                return found;
            }, ct);
            vm = new ProjectImportViewModel(this, list, Path.GetFileName(file), root, checks);
            Status = "Check the list, then click Send. Nothing has been copied yet.";
        });
        if (vm == null) return;
        vm.Refresh(); // the check is over: Send can be clicked
        await Ui!.ShowProjectImport(vm);
    }

    /// <summary>Sends the picked sources to each project. Returns what to show: the outcome, and every problem and note in full.</summary>
    internal async Task<(string Text, string Details)> SendImportList(ProjectImportList list, string root, IReadOnlyList<ProjectEntry> targets,
        IReadOnlySet<string> groups, IReadOnlyCollection<ImportListSource> sources, Func<ImportListSource, string?> licenceOf)
    {
        var done = new List<string>(); var problems = new List<string>(); var notes = new List<string>();
        await RunBusy("Sending the list's files", async ct =>
        {
            foreach (var t in targets)
            {
                var r = await Task.Run(() => ProjectImporter.Send(list, root, t.UnityPath!, groups, sources, licenceOf, MakeProgress(), ct), ct);
                done.Add($"{t.Name}: {r.Written:N0} file(s) sent ({CatalogueExporter.Bytes(r.Bytes)})" + (r.AlreadyThere > 0 ? $", {r.AlreadyThere:N0} already there and kept" : "") +
                         (r.Problems.Count > 0 ? $", {r.Problems.Count:N0} not sent" : "") + ".");
                problems.AddRange(r.Problems); notes.AddRange(r.Notes);
            }
            Status = string.Join(" ", done) + " Switch to Unity and it imports them.";
        });
        LoadProjectLinks();
        var text = done.Count < targets.Count ? string.Join("\n", done.Append(Status))
            : string.Join("\n", done) + "\nSwitch to Unity and it imports them. The Projects page lists each source, and can take its files out again.";
        if (problems.Count > 0) text += "\n\nNot sent:\n" + ProjectImportViewModel.Lines(problems, 10);
        if (notes.Count > 0) text += "\n\nWorth a look:\n" + ProjectImportViewModel.Lines(notes, 10);
        return (text, string.Join(Environment.NewLine, problems.Select(p => "Not sent: " + p).Concat(notes.Select(n => "Note: " + n))));
    }
}
