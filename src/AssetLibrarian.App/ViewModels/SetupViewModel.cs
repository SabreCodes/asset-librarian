using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetLibrarian.Core.Export;
using AssetLibrarian.Core.Model;

namespace AssetLibrarian.App.ViewModels;

/// <summary>One library row on the setup page. The name is editable.</summary>
public partial class SetupLibrary : ObservableObject
{
    [ObservableProperty] private string _name = "";
    public string Root { get; init; } = "";
    [ObservableProperty] private bool _isMain;
    public string Info { get; init; } = "";
}

/// <summary>One game project row on the setup page. The name is editable.</summary>
public partial class SetupProject : ObservableObject
{
    [ObservableProperty] private string _name = "";
    public string UnityPath { get; init; } = "";
    /// <summary>The project has a GitHub repo its asset list should go to.</summary>
    [ObservableProperty] private bool _hasRepo;
    [ObservableProperty] private string _repo = "";
    [ObservableProperty] private string _repoNote = "";
    public bool InCatalogue { get; init; } = true;
    public Action? Changed { get; set; }
    partial void OnHasRepoChanged(bool value) => Changed?.Invoke();
}

/// <summary>
/// First-run setup: where the libraries are, which Unity projects assets go to, and what to do first.
/// Nothing on disk changes here apart from creating a new, empty library folder when asked.
/// </summary>
public partial class SetupViewModel : DialogBase
{
    private readonly MainViewModel _main;
    public ObservableCollection<SetupLibrary> Libraries { get; } = new();
    public ObservableCollection<SetupProject> Projects { get; } = new();
    [ObservableProperty] private string _message = "";
    /// <summary>"import", "scan" or "browse": what happens after Finish.</summary>
    [ObservableProperty] private bool _nextImport;
    [ObservableProperty] private bool _nextScan = true;
    [ObservableProperty] private bool _nextBrowse;

    /// <summary>With "import": the library to import into. Suggests a library just added here that has never been
    /// scanned (you made it for this import), otherwise the main one. Only that library gets scanned first.</summary>
    [ObservableProperty] private SetupLibrary? _importInto;
    public bool ShowImportInto => NextImport && Libraries.Count > 1;
    private readonly List<string> _addedNow = new();
    private bool _suggesting, _importIntoPicked;
    partial void OnNextImportChanged(bool value) { OnPropertyChanged(nameof(ShowImportInto)); SuggestImportInto(); }
    partial void OnImportIntoChanged(SetupLibrary? value) { if (!_suggesting && value != null) _importIntoPicked = true; }

    private void SuggestImportInto()
    {
        OnPropertyChanged(nameof(ShowImportInto));
        if (_importIntoPicked && ImportInto != null && Libraries.Contains(ImportInto)) return;
        _importIntoPicked = false;
        var main = Libraries.FirstOrDefault(l => l.IsMain) ?? Libraries.FirstOrDefault();
        var root = main == null ? null : ImportTarget.Suggest(Libraries.Select(l => l.Root).ToList(), main.Root, _addedNow);
        _suggesting = true;
        ImportInto = root == null ? null : Libraries.FirstOrDefault(l => AppSettings.SamePath(l.Root, root));
        _suggesting = false;
    }
    public bool IsFirstRun { get; }
    public string Intro => IsFirstRun
        ? "Three quick things and you're in. You can change all of this later in Settings."
        : "Change your libraries and projects. Nothing on disk is moved or deleted here.";

    public SetupViewModel(MainViewModel main)
    {
        _main = main;
        IsFirstRun = !main.Settings.SetupDone;
        foreach (var l in main.Settings.Libraries)
            Libraries.Add(new SetupLibrary { Name = l.Name, Root = l.Root, Info = Describe(l.Root) });
        if (Libraries.Count > 0)
        {
            var main0 = Libraries.FirstOrDefault(l => main.Settings.LibraryRoot != null && AppSettings.SamePath(l.Root, main.Settings.LibraryRoot)) ?? Libraries[0];
            main0.IsMain = true;
        }
        foreach (var p in main.Settings.Projects.Where(p => p.UnityPath != null))
            AddProjectRow(new SetupProject { Name = p.Name, UnityPath = p.UnityPath!, HasRepo = p.CatalogueRepo != null, Repo = p.CatalogueRepo ?? "", InCatalogue = p.InCatalogue });
        _tokenSaved = main.Settings.GetToken() != null;
        SuggestImportInto();
    }

    private void AddProjectRow(SetupProject row)
    {
        row.Changed = () => OnPropertyChanged(nameof(AnyRepo));
        Projects.Add(row);
        OnPropertyChanged(nameof(AnyRepo));
    }

    // ---------- GitHub (optional): per-project repos and the token ----------

    /// <summary>True when any project has a GitHub repo ticked: then the token walkthrough shows.</summary>
    public bool AnyRepo => Projects.Any(p => p.HasRepo);
    private readonly bool _tokenSaved;
    public string TokenState => NewToken.Trim().Length > 0 ? "New token typed: it's saved (encrypted for your Windows account) when you click Finish."
        : _tokenSaved ? "A token is already saved. Paste a new one only to replace it." : "No token saved yet.";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(TokenState))] private string _newToken = "";
    [ObservableProperty] private string _gitHubResult = "";

    /// <summary>Opens GitHub's "new fine-grained token" page with the name and Contents: Read and write filled in
    /// (GitHub's documented URL parameters). You still pick the repos.</summary>
    [RelayCommand]
    private void OpenTokenPage()
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://github.com/settings/personal-access-tokens/new?name=Asset+Librarian&description=Uploads+asset+lists+to+the+asset-catalogue+branch&contents=write") { UseShellExecute = true }); }
        catch (Exception e) { GitHubResult = "Couldn't open the browser: " + e.Message; }
    }

    /// <summary>Reads the repo from the project's git settings (its "origin" remote on github.com).</summary>
    [RelayCommand]
    private void FindRepo(SetupProject? p)
    {
        if (p == null) return;
        var found = AssetLibrarian.Core.Sync.GitRemote.FindGitHubRepo(p.UnityPath);
        if (found == null) { p.RepoNote = "No GitHub repo found in this project's git settings. Type it as owner/repo."; return; }
        p.Repo = found; p.HasRepo = true; p.RepoNote = "Found in the project's git settings.";
    }

    private static string? CleanRepo(string text)
    {
        text = text.Trim();
        if (text.StartsWith("http", StringComparison.OrdinalIgnoreCase) || text.Contains("github.com")) text = AssetLibrarian.Core.Sync.GitRemote.FromUrl(text) ?? text;
        return AssetLibrarian.Core.Sync.CatalogueTargets.Split(text) != null ? text : null;
    }

    /// <summary>Checks the token and that it can write to each ticked project's repo.</summary>
    [RelayCommand]
    private async Task TestGitHub()
    {
        var token = NewToken.Trim().Length > 0 ? NewToken.Trim() : _main.Settings.GetToken();
        if (token == null) { GitHubResult = "Paste a token first (steps above)."; return; }
        GitHubResult = "Checking...";
        try
        {
            var (login, problem) = await new AssetLibrarian.Core.Sync.GitHubSync("", "", _main.Settings.GitHubBranch, token).WhoAmIAsync();
            if (problem != null) { GitHubResult = problem; return; }
            var lines = new List<string> { $"The token works (account {login})." };
            foreach (var p in Projects.Where(p => p.HasRepo))
            {
                var repo = CleanRepo(p.Repo);
                if (repo == null) { lines.Add($"{p.Name}: type the repo as owner/repo, e.g. yourname/your-game."); continue; }
                var (o, r) = AssetLibrarian.Core.Sync.CatalogueTargets.Split(repo)!.Value;
                lines.Add($"{p.Name} → {repo}: " + (await new AssetLibrarian.Core.Sync.GitHubSync(o, r, _main.Settings.GitHubBranch, token).CheckAsync() ?? "OK, the token can write to it."));
            }
            if (_main.Settings.GitHubOwner.Trim().Length == 0 && login != null) _main.Settings.GitHubOwner = login;
            GitHubResult = string.Join("\n", lines);
        }
        catch (Exception ex) { GitHubResult = "Couldn't reach GitHub: " + ex.Message; }
    }

    public bool CanFinish => Libraries.Count > 0;

    private static string Describe(string root)
    {
        if (!Directory.Exists(root)) return "⚠ Folder not found (drive unplugged?)";
        if (File.Exists(Path.Combine(root, ".assetlibrarian", "catalogue.json.gz"))) return "Existing Asset Librarian library";
        try { return Directory.EnumerateFileSystemEntries(root).Any() ? "Folder with files, not scanned yet" : "Empty folder (new library)"; }
        catch (Exception) { return ""; }
    }

    private void AddLibraryRow(string folder)
    {
        if (Libraries.Any(l => AppSettings.SamePath(l.Root, folder))) { Message = "That library is already in the list."; return; }
        var row = new SetupLibrary { Name = LibraryEntry.DefaultName(folder), Root = Path.GetFullPath(folder), Info = Describe(folder), IsMain = Libraries.Count == 0 };
        Libraries.Add(row);
        _addedNow.Add(row.Root);
        Message = "";
        OnPropertyChanged(nameof(CanFinish));
        SuggestImportInto();
    }

    [RelayCommand]
    private async Task AddExistingLibrary()
    {
        if (_main.Ui == null) return;
        var folder = await _main.Ui.PickFolder("Choose a folder that already holds assets (an existing library)");
        if (folder != null) AddLibraryRow(folder);
    }

    [RelayCommand]
    private async Task CreateLibrary()
    {
        if (_main.Ui == null) return;
        var parent = await _main.Ui.PickFolder("Choose where the new library goes. A folder called 'Asset Library' is made inside it.");
        if (parent == null) return;
        var folder = Path.Combine(parent, "Asset Library");
        for (int i = 2; Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any(); i++) folder = Path.Combine(parent, $"Asset Library {i}");
        Directory.CreateDirectory(folder);
        AddLibraryRow(folder);
    }

    [RelayCommand]
    private void MakeMain(SetupLibrary? pick)
    {
        if (pick == null) return;
        foreach (var l in Libraries) l.IsMain = l == pick;
        SuggestImportInto();
    }

    /// <summary>Only takes the library off this list. The folder and its files stay exactly as they are.</summary>
    [RelayCommand]
    private void RemoveLibrary(SetupLibrary? l)
    {
        if (l == null) return;
        Libraries.Remove(l);
        if (l.IsMain && Libraries.Count > 0) Libraries[0].IsMain = true;
        OnPropertyChanged(nameof(CanFinish));
        SuggestImportInto();
    }

    [RelayCommand]
    private async Task AddProject()
    {
        if (_main.Ui == null) return;
        var picked = await _main.Ui.PickFolder("Choose a Unity project folder (the one with Assets and ProjectSettings inside)");
        if (picked == null) return;
        var folder = UnityExporter.FindProjectNear(picked);
        if (folder == null)
        {
            Message = $"No Unity project found in {picked}. In Unity Hub, click ⋯ next to the project and choose Show in Explorer, then pick that folder.";
            return;
        }
        if (Projects.Any(p => AppSettings.SamePath(p.UnityPath, folder))) { Message = "That project is already in the list."; return; }
        var row = new SetupProject { Name = LibraryEntry.DefaultName(folder), UnityPath = folder };
        // Already a GitHub repo? Offer it straight away (you can untick it).
        if (AssetLibrarian.Core.Sync.GitRemote.FindGitHubRepo(folder) is { } found) { row.Repo = found; row.HasRepo = true; row.RepoNote = "Found in the project's git settings."; }
        AddProjectRow(row);
        Message = "";
    }

    [RelayCommand]
    private void RemoveProject(SetupProject? p)
    {
        if (p != null) Projects.Remove(p);
        OnPropertyChanged(nameof(AnyRepo));
    }

    [RelayCommand]
    private void Finish()
    {
        if (Libraries.Count == 0) { Message = "Add at least one library first (an existing folder, or a new empty one)."; return; }
        if (Projects.FirstOrDefault(p => p.HasRepo && CleanRepo(p.Repo) == null) is { } bad)
        { Message = $"{bad.Name}: type its GitHub repo as owner/repo (e.g. yourname/your-game), or untick 'It has a GitHub repo'."; return; }
        var s = _main.Settings;
        s.Libraries = Libraries.Select(l => new LibraryEntry { Name = string.IsNullOrWhiteSpace(l.Name) ? LibraryEntry.DefaultName(l.Root) : l.Name.Trim(), Root = l.Root }).ToList();
        var before = s.Projects.ToList();
        s.Projects = Projects.Select(p =>
        {
            // Keep what this page doesn't show (the project's app, its Available links) for projects already in the list.
            var old = before.FirstOrDefault(o => o.UnityPath != null && AppSettings.SamePath(o.UnityPath, p.UnityPath));
            return new ProjectEntry
            {
                Name = string.IsNullOrWhiteSpace(p.Name) ? LibraryEntry.DefaultName(p.UnityPath) : p.Name.Trim(), UnityPath = p.UnityPath,
                CatalogueRepo = p.HasRepo ? CleanRepo(p.Repo) : null, InCatalogue = p.InCatalogue,
                App = old?.App ?? AssetLibrarian.Core.Projects.ProjectApp.Unity, Available = old?.Available ?? new(),
            };
        }).ToList();
        if (NewToken.Trim().Length > 0) s.SetToken(NewToken.Trim());
        var mainLib = Libraries.FirstOrDefault(l => l.IsMain) ?? Libraries[0];
        s.LibraryRoot = mainLib.Root;
        s.ViewAllLibraries = false;
        if (s.UnityProject == null || !s.Projects.Any(p => p.UnityPath != null && AppSettings.SamePath(p.UnityPath, s.UnityProject)))
            s.UnityProject = s.Projects.FirstOrDefault()?.UnityPath;
        s.SetupDone = true;
        s.Save();
        _ = _main.FinishSetup(NextImport ? "import" : NextScan ? "scan" : "browse", NextImport ? (ImportInto ?? mainLib).Root : null);
        if (NewToken.Trim().Length > 0) _ = _main.CheckTokenAsync();
        Close();
    }
}
