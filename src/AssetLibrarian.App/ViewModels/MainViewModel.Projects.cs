using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetLibrarian.Core.Export;
using AssetLibrarian.Core.Scanning;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Projects;

namespace AssetLibrarian.App.ViewModels;

public partial class LinkItem : ObservableObject
{
    public LinkItem(ProjectLink link, string library, LinkStatus status)
    {
        Link = link; Library = library; Status = status;
    }
    public ProjectLink Link { get; }
    public string Name => Link.Name;
    public string Library { get; }
    public LinkStatus Status { get; }
    public string StatusText => Status.Text;
    public bool HasProblem => Status.State is LinkState.MissingInUnity or LinkState.NotInLibrary;
    public string Glyph => Link.IsPack ? "📦" : Link.IsImport ? "📋" : AssetItem.GlyphFor(Link.Kind);
    public string Details => Link.IsImport
        ? $"From a JSON list · {Link.ImportedFrom} · {Link.Licence ?? "licence not known"} · sent {Link.Added:d MMM yyyy}"
        : Link.IsPack
        ? $"Whole pack · {Library} · {Link.AssetPath} · sent {Link.Added:d MMM yyyy}"
        : $"{Library} · {Link.AssetPath}{(Link.InnerPath != null ? " › " + Link.InnerPath : "")} · linked {Link.Added:d MMM yyyy}";
    [ObservableProperty] private bool _isChecked;
}

/// <summary>One app in the Projects page's ➕ Add project menu.</summary>
public sealed record AppMenuItem(string Header, System.Windows.Input.ICommand Command, AppInfo App);

/// <summary>One "Add to &lt;project&gt;" entry in the Library page's menu.</summary>
public sealed record ProjectMenuItem(string Header, System.Windows.Input.ICommand Command, ProjectEntry Project);

/// <summary>Projects: assets are linked (files stay in the library) and the app keeps copies in the project (Unity, Godot, a Blender folder...).</summary>
public partial class MainViewModel
{
    public ObservableCollection<ProjectEntry> ProjectChoices { get; } = new();
    public ObservableCollection<LinkItem> ProjectLinks { get; } = new();
    public ObservableCollection<ProjectMenuItem> AddToProjectMenu { get; } = new();
    [ObservableProperty] private ProjectEntry? _selectedProject;
    [ObservableProperty] private string _projectSummary = "";
    [ObservableProperty] private bool _removalPending;
    [ObservableProperty] private string _removalText = "";
    [ObservableProperty] private bool _canPutBack;
    private RemovalPlan? _plan;
    private ProjectManifest? _manifest;

    public bool HasProjects => ProjectChoices.Count > 0;

    internal void RefreshProjectChoices()
    {
        var keep = Settings.UnityProject;
        ProjectChoices.Clear();
        AddToProjectMenu.Clear();
        foreach (var p in Settings.Projects.Where(p => p.UnityPath != null))
        {
            ProjectChoices.Add(p);
            AddToProjectMenu.Add(new ProjectMenuItem($"Add to {p.Name} ({ProjectApps.Info(p.App).Name})", AddToProjectCommand, p));
        }
        SelectedProject = ProjectChoices.FirstOrDefault(p => keep != null && AppSettings.SamePath(p.UnityPath!, keep)) ?? ProjectChoices.FirstOrDefault();
        OnPropertyChanged(nameof(HasProjects));
    }

    /// <summary>The ➕ Add project menu: one entry per app a project can be for.</summary>
    public IReadOnlyList<AppMenuItem> AddProjectMenu => _addProjectMenu ??= ProjectApps.All
        .Select(a => new AppMenuItem($"{a.Glyph} {a.Name}…", AddProjectFolderCommand, a)).ToList();
    private List<AppMenuItem>? _addProjectMenu;
    public AppInfo SelectedProjectApp => ProjectApps.Info(SelectedProject?.App ?? ProjectApp.Unity);
    public bool IsUnitySelected => (SelectedProject?.App ?? ProjectApp.Unity) == ProjectApp.Unity;
    public string ProjectAppText => SelectedProject == null ? "" : $"{SelectedProjectApp.Glyph} {SelectedProjectApp.Name} project. Files go to {SelectedProjectApp.WhereFilesGo}.";
    public string ProjectHowTo => SelectedProject == null ? "" : SelectedProjectApp.HowToUse;

    public string AddToProjectText => SelectedProject == null ? "🎮 Add to project" : "🎮 Add to " + SelectedProject.Name;

    // ---------- AI catalogue per project ----------
    [ObservableProperty] private string _projectCatalogueRepo = "";
    [ObservableProperty] private bool _projectInCatalogue = true;
    [ObservableProperty] private string _projectCatalogueText = "";

    private void LoadProjectCatalogue(ProjectEntry? p)
    {
        _projectCatalogueRepo = p?.CatalogueRepo ?? ""; OnPropertyChanged(nameof(ProjectCatalogueRepo));
        _projectInCatalogue = p?.InCatalogue ?? true; OnPropertyChanged(nameof(ProjectInCatalogue));
        ProjectCatalogueText = DescribeProjectCatalogue(p);
    }

    private string DescribeProjectCatalogue(ProjectEntry? p)
    {
        if (p == null) return "";
        if (!p.InCatalogue) return "Left out: this project's asset list isn't uploaded.";
        var branch = Settings.GitHubBranch;
        if (Core.Sync.CatalogueTargets.Split(p.CatalogueRepo) is { } r) return $"The list of assets this project uses goes to {r.Owner}/{r.Repo}, branch {branch} (not your code branches).";
        return Settings.GitHubRepo.Length > 0
            ? $"The list of assets this project uses goes to your master repo {Settings.GitHubOwner}/{Settings.GitHubRepo}, branch {branch}, in projects/{Core.Sync.CatalogueTargets.Folder(p.Name)}."
            : "Not uploaded yet: set a repo here, or a master catalogue repo in Settings.";
    }

    partial void OnProjectInCatalogueChanged(bool value)
    {
        if (SelectedProject == null) return;
        SelectedProject.InCatalogue = value;
        Settings.Save();
        ProjectCatalogueText = DescribeProjectCatalogue(SelectedProject);
    }

    [RelayCommand]
    private void DetectProjectRepo()
    {
        var path = SelectedProject?.UnityPath;
        if (path == null) return;
        var found = Core.Sync.GitRemote.FindGitHubRepo(path);
        if (found == null) { Status = "This project folder isn't in a GitHub repo (no GitHub remote in its git settings). Type owner/repo, or leave it empty for the master repo."; return; }
        ProjectCatalogueRepo = found;
        Status = $"Found {found}. Click Save to use it.";
    }

    [RelayCommand]
    private void SaveProjectCatalogue()
    {
        if (SelectedProject == null) return;
        var text = ProjectCatalogueRepo.Trim();
        if (text.StartsWith("http", StringComparison.OrdinalIgnoreCase) || text.Contains("github.com")) text = Core.Sync.GitRemote.FromUrl(text) ?? text;
        if (text.Length > 0 && Core.Sync.CatalogueTargets.Split(text) == null) { Status = "Type the repo as owner/repo, e.g. yourname/your-game."; return; }
        SelectedProject.CatalogueRepo = text.Length > 0 ? text : null;
        ProjectCatalogueRepo = text;
        Settings.Save();
        ProjectCatalogueText = DescribeProjectCatalogue(SelectedProject);
        Status = "Saved. The next catalogue sync uploads this project's list there.";
    }

    partial void OnSelectedProjectChanged(ProjectEntry? value)
    {
        LoadProjectCatalogue(value);
        LoadProjectAvailable(value);
        OnPropertyChanged(nameof(AddToProjectText));
        RemovalPending = false;
        OnPropertyChanged(nameof(SelectedProjectApp)); OnPropertyChanged(nameof(IsUnitySelected));
        OnPropertyChanged(nameof(ProjectAppText)); OnPropertyChanged(nameof(ProjectHowTo));
        if (value?.UnityPath != null && (Settings.UnityProject == null || !AppSettings.SamePath(Settings.UnityProject, value.UnityPath)))
        {
            Settings.UnityProject = value.UnityPath;
            Settings.Save();
            UnityProjectText = value.UnityPath;
        }
        LoadProjectLinks();
    }

    private string LibraryLabel(string root) =>
        Settings.Libraries.FirstOrDefault(l => AppSettings.SamePath(l.Root, root))?.Name ?? LibraryEntry.DefaultName(root);

    /// <summary>The library a link points at, with its catalogue: an open one if it's loaded, else read from disk.</summary>
    private LibraryView? LibraryFor(string root)
    {
        var open = _views.FirstOrDefault(v => AppSettings.SamePath(v.Paths.Root, root) && v.Catalogue != null);
        if (open != null) return open;
        var entry = Settings.Libraries.FirstOrDefault(l => AppSettings.SamePath(l.Root, root)) ?? new LibraryEntry { Name = LibraryEntry.DefaultName(root), Root = root };
        var v = LoadView(entry);
        return v.Catalogue == null ? null : v;
    }

    public IReadOnlyList<string> LinkSortChoices { get; } = new[] { "Name A to Z", "Name Z to A", "Kind", "Newest linked first", "Needs attention first" };
    [ObservableProperty] private string _linkSort = "Name A to Z";
    partial void OnLinkSortChanged(string value)
    {
        var order = LinkSort == "Needs attention first"
            ? ProjectLinks.OrderByDescending(i => i.HasProblem).ThenBy(i => i.Name, AssetLibrarian.Core.Preview.NaturalOrder.Instance).ToList()
            : SortLinks(ProjectLinks.Select(i => i.Link)).Select(l => ProjectLinks.First(i => i.Link == l)).ToList();
        ProjectLinks.Clear(); foreach (var i in order) ProjectLinks.Add(i);
    }

    private IEnumerable<ProjectLink> SortLinks(IEnumerable<ProjectLink> links)
    {
        var name = AssetLibrarian.Core.Preview.NaturalOrder.Instance;
        return LinkSort switch
        {
            "Name Z to A" => links.OrderByDescending(l => l.Name, name),
            "Kind" => links.OrderBy(l => l.Kind.ToString()).ThenBy(l => l.Name, name),
            "Newest linked first" => links.OrderByDescending(l => l.Added),
            _ => links.OrderBy(l => l.Name, name),
        };
    }

    internal void LoadProjectLinks()
    {
        ProjectLinks.Clear();
        _manifest = null;
        var project = SelectedProject?.UnityPath;
        var app = SelectedProjectApp;
        if (project == null || !ProjectApps.IsProject(app.App, project))
        {
            ProjectSummary = project == null ? "Add a project to start: click ➕ Add project and pick the app it's for." : $"Can't find the {app.Name} project at {project}. Has the folder moved?";
            CanPutBack = false;
            return;
        }
        try { _manifest = ProjectSync.Load(project); }
        catch (Exception e) { ProjectSummary = $"Couldn't read {ProjectSync.ManifestName}: {e.Message}"; return; }
        var libs = new Dictionary<string, LibraryView?>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in SortLinks(_manifest.Links))
        {
            LibraryView? lib = null;
            if (!l.IsImport && !libs.TryGetValue(l.Library, out lib)) libs[l.Library] = lib = LibraryFor(l.Library);
            var has = l.IsImport || lib?.Catalogue != null && (l.IsPack
                ? lib.Catalogue.Packs.Any(p => p.Key.Equals(l.PackKey, StringComparison.OrdinalIgnoreCase))
                : ProjectSync.Resolve(l, lib.Catalogue) != null);
            ProjectLinks.Add(new LinkItem(l, LibraryLabel(l.Library), ProjectSync.Status(project, l, has, app: app.Name)));
        }
        var problems = ProjectLinks.Count(i => i.HasProblem);
        ProjectSummary = ProjectLinks.Count == 0
            ? "Nothing sent to this project yet, so no files were copied into it. To send some, select assets in Library and click 🎮 Add to project, or right-click a pack on the Packs page and choose Send whole pack to."
            : $"{ProjectLinks.Count} linked item(s), {ProjectLinks.Sum(i => i.Status.Present)} file(s) in {app.Name}" +
              (problems > 0 ? $". {problems} need attention: click Put back missing files." : ". Everything is in place.");
        CanPutBack = Settings.Libraries.Any(l => Directory.Exists(l.Root) && ProjectSync.RemovalBatches(new LibraryPaths(l.Root))
            .Any(b => b.Contains("Removed from " + Core.Organising.OrganisePlanner.Safe(LibraryEntry.DefaultName(project)), StringComparison.OrdinalIgnoreCase)));
    }

    [RelayCommand]
    private async Task AddToProject(ProjectEntry? target)
    {
        target ??= SelectedProject;
        if (Selection.Count == 0) { Status = "Select some assets first."; return; }
        if (target?.UnityPath == null) { await ChooseProject(ProjectApp.Unity); RefreshProjectChoices(); target = SelectedProject; if (target?.UnityPath == null) return; }
        var app = target.App; var appName = ProjectApps.Info(app).Name;
        if (!ProjectApps.IsProject(app, target.UnityPath)) { Status = $"Can't find the {appName} project at {target.UnityPath}."; return; }
        if (SelectedProject != target) SelectedProject = target;
        var project = target.UnityPath;
        var picked = Selection.Where(s => s.View?.Catalogue != null && s.View.Relations != null).GroupBy(s => s.View!).ToList();
        await RunBusy("Adding to " + target.Name, async ct =>
        {
            var m = ProjectSync.Load(project);
            int written = 0, there = 0, materials = 0; var problems = new List<string>(); var packages = new List<string>();
            foreach (var g in picked)
            {
                var v = g.Key;
                var r = await Task.Run(() => ProjectSync.Link(project, m, v.Paths, v.Catalogue!, g.Select(s => s.Record).ToList(),
                    a => ProjectSync.Needs(a, v.Catalogue!, v.Relations!, v.Groups), Settings.UnityExportBase, ct, app), ct);
                written += r.Written; there += r.AlreadyThere; problems.AddRange(r.Problems); packages.AddRange(r.PackagesToOpen);
                if (app == ProjectApp.Unity) materials += ColourMaterials(project, m, v, g.Select(s => s.Record));
            }
            foreach (var pkg in packages)
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(pkg) { UseShellExecute = true }); }
                catch (Exception e) { problems.Add($"couldn't open {Path.GetFileName(pkg)}: {e.Message}"); }
            }
            Status = $"Linked {Selection.Count} asset(s) to {target.Name}: {written} file(s) copied into {appName}" +
                     (there > 0 ? $", {there} already there" : "") +
                     (packages.Count > 0 ? $", {packages.Count} package(s) opened in Unity's import window (not tracked)" : "") +
                     (materials > 0 ? $", {materials} colour material(s) for Unity to make" : "") +
                     (problems.Count > 0 ? $". {problems.Count} problem(s): {problems[0]}" : app == ProjectApp.Unity ? ". Switch to Unity and it imports them." : $". {ProjectApps.Info(app).HowToUse}");
        });
        LoadProjectLinks();
    }

    /// <summary>What sending a whole pack to a project would do, for the check before it's sent. Nothing is written.</summary>
    public (int Files, long Bytes, int NotUsed, string? Warning) PackSendPreview(PackCard card, ProjectEntry target)
    {
        var warning = ProjectAvailability.Warning(card.View.Paths.Root, card.Info);
        if (card.View.Catalogue == null) return (0, 0, 0, warning);
        var (files, bytes, notUsed) = ProjectSync.PackSendSize(card.View.Catalogue, card.Info.Key, target.App);
        return (files, bytes, notUsed, warning);
    }

    /// <summary>Sends every file of a pack that the project's app uses, as one link (Projects lists it as the pack). Never overwrites.</summary>
    public Task SendPack(PackCard card, ProjectEntry target) => SendPacks(new[] { card }, target);

    /// <summary>Sends several whole packs to one project, one link each, in one go. Never overwrites.</summary>
    public async Task SendPacks(IReadOnlyList<PackCard> cards, ProjectEntry target)
    {
        var app = target.App; var appName = ProjectApps.Info(app).Name;
        var project = target.UnityPath;
        if (project == null || !ProjectApps.IsProject(app, project)) { Status = $"Can't find the {appName} project at {project}. Has the folder moved?"; return; }
        var send = cards.Where(c => c.View.Catalogue != null).ToList();
        if (send.Count == 0) return;
        var what = send.Count == 1 ? send[0].Info.Name : $"{send.Count} packs";
        await RunBusy($"Sending {what} to {target.Name}", async ct =>
        {
            var m = ProjectSync.Load(project);
            int written = 0, there = 0; var problems = new List<string>();
            foreach (var card in send)
            {
                ct.ThrowIfCancellationRequested();
                var r = await Task.Run(() => ProjectSync.LinkPack(project, m, card.View.Paths, card.View.Catalogue!, card.Info, Settings.UnityExportBase, ct, app), ct);
                written += r.Written; there += r.AlreadyThere; problems.AddRange(r.Problems.Select(x => $"{card.Info.Name}: {x}"));
            }
            Status = $"Sent {what} to {target.Name}: {written:N0} file(s) copied into {appName}" +
                     (there > 0 ? $", {there:N0} already there (never overwritten)" : "") +
                     (problems.Count > 0 ? $". {problems.Count} problem(s): {problems[0]}" : app == ProjectApp.Unity ? ". Switch to Unity and it imports them." : $". {ProjectApps.Info(app).HowToUse}");
        });
        if (SelectedProject == target) LoadProjectLinks();
    }

    /// <summary>Colour (texture sheet) models: remember the ticked colours on the link and ask Unity for one material each.
    /// Installs or updates the Unity add-on first, since it's what makes the materials.</summary>
    private int ColourMaterials(string project, ProjectManifest m, LibraryView v, IEnumerable<AssetRecord> assets)
    {
        int n = 0;
        foreach (var a in assets)
        {
            if (v.Groups?.GroupFor(a.Id) is not { Colours.Count: > 0 } g || ProjectSync.Find(m, v.Paths.Root, a) is not { } link) continue;
            var picked = PickedColours(a);
            if (picked != null) link.Colours = picked;
            EnsureAddon(project);
            n += ProjectSync.QueueColourMaterials(project, m, link, g, v.Catalogue!);
        }
        return n;
    }

    /// <summary>Writes our Unity add-on script into the project when it's missing or older than this app's copy.</summary>
    internal static bool EnsureAddon(string project)
    {
        var dest = Path.Combine(project, CompanionPath.Replace('/', Path.DirectorySeparatorChar));
        using var res = typeof(MainViewModel).Assembly.GetManifestResourceStream("AssetLibrarianInbox.cs")!;
        using var sr = new StreamReader(res);
        var text = sr.ReadToEnd();
        if (File.Exists(dest) && File.ReadAllText(dest) == text) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        File.WriteAllText(dest, text); // only ever this one script file of ours
        return true;
    }

    [RelayCommand]
    private async Task SyncProject()
    {
        var project = SelectedProject?.UnityPath;
        if (project == null || _manifest == null) { Status = "Pick a project first."; return; }
        var app = SelectedProject!.App; var appName = ProjectApps.Info(app).Name;
        if (_manifest.Links.Count == 0)
        {
            Status = "Nothing has been sent to this project, so there are no files to put back. To update the AI list, click ☁ Sync AI catalogue.";
            return;
        }
        var m = _manifest;
        await RunBusy("Putting back missing files in " + SelectedProject!.Name, async ct =>
        {
            var cache = new Dictionary<string, LibraryView?>(StringComparer.OrdinalIgnoreCase);
            var r = await Task.Run(() => ProjectSync.Sync(project, m,
                root =>
                {
                    if (!cache.TryGetValue(root, out var v)) cache[root] = v = LibraryFor(root);
                    return v?.Catalogue == null ? null : (v.Paths, v.Catalogue);
                },
                (a, paths, cat) =>
                {
                    var v = cache.Values.First(x => x?.Catalogue == cat)!;
                    return ProjectSync.Needs(a, cat, v.Relations!, v.Groups);
                }, Settings.UnityExportBase, ct, app), ct);
            foreach (var link in m.Links.Where(l => app == ProjectApp.Unity && l.Copies.Any(c => c.Size == ProjectSync.MadeInUnity)).ToList())
            {
                var v = cache.GetValueOrDefault(link.Library);
                var a = v?.Catalogue == null ? null : ProjectSync.Resolve(link, v.Catalogue);
                if (a != null && v!.Groups?.GroupFor(a.Id) is { Colours.Count: > 0 } g)
                {
                    EnsureAddon(project);
                    ProjectSync.QueueColourMaterials(project, m, link, g, v.Catalogue!); // Unity makes only the missing ones
                }
            }
            Status = $"Sync done: {r.Written} file(s) put into {appName}, {r.AlreadyThere} already there (never overwritten)" +
                     (r.Problems.Count > 0 ? $". {r.Problems.Count} problem(s): {r.Problems[0]}" : ".");
        });
        LoadProjectLinks();
    }

    [RelayCommand]
    private void AskRemoveFromProject()
    {
        var project = SelectedProject?.UnityPath;
        var chosen = ProjectLinks.Where(i => i.IsChecked).Select(i => i.Link).ToList();
        if (project == null || _manifest == null) return;
        if (chosen.Count == 0) { Status = "Tick the assets to remove from the project first."; return; }
        _plan = ProjectSync.PlanRemoval(project, _manifest, chosen);
        RemovalText = $"Remove {chosen.Count} asset(s) from {SelectedProject!.Name}? " +
                      $"{_plan.ToMove.Count} file(s) ({CatalogueExporter.Bytes(_plan.Bytes)}) the app copied will be taken out of the {SelectedProjectApp.Name} project. " +
                      "They're moved to _ToDelete in your library, not deleted, so Put back can undo it. " +
                      $"Anything in those folders that the app didn't put there stays. If a scene uses these assets, {SelectedProjectApp.Name} will show them as missing." +
                      (_plan.Shared.Count > 0 ? $" {_plan.Shared.Count} file(s) stay because another linked asset uses them." : "") +
                      (_plan.Edited.Count > 0 ? $" {_plan.Edited.Count} file(s) stay because they were changed inside {SelectedProjectApp.Name}: {string.Join(", ", _plan.Edited.Take(3).Select(Path.GetFileName))}." : "");
        RemovalPending = true;
    }

    [RelayCommand] private void CancelRemove() { RemovalPending = false; _plan = null; }

    [RelayCommand]
    private async Task ConfirmRemove()
    {
        var project = SelectedProject?.UnityPath;
        if (project == null || _manifest == null || _plan == null) return;
        var plan = _plan; var m = _manifest;
        RemovalPending = false; _plan = null;
        // Files from a JSON list came from an archive folder, which is never written to: they go to a real library's _ToDelete.
        var first = plan.Links.FirstOrDefault(l => !l.IsImport)?.Library;
        var known = first != null && (Settings.Libraries.Any(l => AppSettings.SamePath(l.Root, first)) || Directory.Exists(first));
        var home = known ? first : Settings.LibraryRoot ?? Settings.Libraries.FirstOrDefault()?.Root;
        if (home == null) { Status = "Add a library first (Settings): removed files are kept in its _ToDelete folder."; return; }
        var lib = new LibraryPaths(home);
        await RunBusy("Removing from " + SelectedProject!.Name, async ct =>
        {
            var app = SelectedProject!.App;
            var (moved, batch, problems) = await Task.Run(() => ProjectSync.Remove(project, m, plan, lib, app), ct);
            Status = $"Removed {plan.Links.Count} asset(s) from {SelectedProject!.Name}: {moved} file(s) moved to {Path.GetRelativePath(lib.Root, batch)}." +
                     (problems.Count > 0 ? $" {problems.Count} problem(s): {problems[0]}" : " Click Put back to undo.");
        });
        LoadProjectLinks();
    }

    [RelayCommand]
    private async Task PutBackRemoval()
    {
        var project = SelectedProject?.UnityPath;
        if (project == null) return;
        var tag = "Removed from " + Core.Organising.OrganisePlanner.Safe(LibraryEntry.DefaultName(project));
        var batches = Settings.Libraries.Where(l => Directory.Exists(l.Root))
            .SelectMany(l => ProjectSync.RemovalBatches(new LibraryPaths(l.Root)))
            .Where(b => b.Contains(tag, StringComparison.OrdinalIgnoreCase)).OrderByDescending(Path.GetFileName).ToList();
        if (batches.Count == 0) { Status = "Nothing to put back."; return; }
        var batch = batches[0]; // the most recent removal
        await RunBusy("Putting back", async ct =>
        {
            var (n, problems) = await Task.Run(() => ProjectSync.PutBack(batch), ct);
            Status = $"Put back {n} file(s) into {SelectedProject!.Name} and linked the assets again." + (problems.Count > 0 ? $" {problems.Count} left in _ToDelete: {problems[0]}" : "");
        });
        LoadProjectLinks();
    }

    [RelayCommand] private void TickAllLinks() { var on = ProjectLinks.Any(i => !i.IsChecked); foreach (var i in ProjectLinks) i.IsChecked = on; }

    [RelayCommand]
    private async Task AddProjectFolder(AppInfo? app)
    {
        await ChooseProject(app?.App ?? ProjectApp.Unity);
        RefreshProjectChoices();
    }

    /// <summary>Asks for a project folder for <paramref name="app"/> and adds it to the project list (or picks it if it's there).</summary>
    private async Task ChooseProject(ProjectApp app)
    {
        if (app == ProjectApp.Unity) { await ChooseUnityProject(); return; }
        if (Ui == null) return;
        var info = ProjectApps.Info(app);
        var picked = await Ui.PickFolder(info.PickPrompt);
        if (picked == null) return;
        var folder = ProjectApps.FindProjectNear(app, picked);
        if (folder == null)
        {
            Status = app == ProjectApp.Godot
                ? $"No single Godot project found in {picked}. Pick the folder that has project.godot inside it."
                : $"No single Unreal project found in {picked}. Pick the folder that has your .uproject file inside it.";
            return;
        }
        var existing = Settings.Projects.FirstOrDefault(p => p.UnityPath != null && AppSettings.SamePath(p.UnityPath, folder));
        if (existing == null)
        {
            existing = new ProjectEntry { Name = LibraryEntry.DefaultName(folder), UnityPath = folder, App = app };
            Settings.Projects.Add(existing);
            Status = $"Added the {info.Name} project {existing.Name}. {info.HowToUse}";
        }
        else Status = $"{existing.Name} is already in your projects (as a {ProjectApps.Info(existing.App).Name} project).";
        Settings.UnityProject = folder;
        Settings.Save();
        UnityProjectText = folder;
    }

    [RelayCommand]
    private void OpenProjectFolder()
    {
        var p = SelectedProject?.UnityPath;
        if (p == null || !Directory.Exists(p)) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(p) { UseShellExecute = true }); }
        catch (Exception e) { Status = $"Couldn't open {p}: {e.Message}"; }
    }
}
