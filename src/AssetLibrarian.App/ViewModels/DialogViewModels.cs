using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetLibrarian.Core.Export;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using AssetLibrarian.Core.Scanning;
using AssetLibrarian.Core.Sync;

namespace AssetLibrarian.App.ViewModels;

/// <summary>Things only the window can do (pickers, result pages, selecting rows). Each Show… opens its page and
/// completes when that page is closed.</summary>
public interface IUiHost
{
    Task<string?> PickFolder(string title);
    Task<string?> PickFile(string title, string typeName = "Delete list", params string[] patterns);
    Task<string?> PickUndo(List<string> batches);
    Task ShowOrganise(OrganiseViewModel vm);
    Task ShowDuplicates(DuplicatesViewModel vm);
    Task ShowSmartTags(SmartTagsViewModel vm);
    Task ShowProjectImport(ProjectImportViewModel vm);
    Task ShowDeleteReview(DeleteReviewViewModel vm);
    Task ShowSettings(SettingsViewModel vm);
    Task ShowSetup(SetupViewModel vm);
    Task ShowImportReview(ImportReviewViewModel vm);
    Task ShowBlendReview(BlendReviewViewModel vm);
    Task ShowLinkVariants(LinkVariantsViewModel vm);
    Task ShowLooseImport(LooseImportViewModel vm);
    Task ShowAlreadyImported(AlreadyImportedViewModel vm);
    Task<List<string>> PickFiles(string title, string[] patterns);
    /// <summary>A pop-up with a question and two buttons; true when the first (main) button was clicked.</summary>
    Task<bool> Ask(string title, string message, string yes, string no);
    /// <summary>A pop-up with up to three buttons: 1 = the first (main) button, 2 = the second (when given), 0 = the last one or closed.</summary>
    Task<int> Choose(string title, string message, string first, string? second, string close);
    void Navigate(string tag);
    Task CopyText(string text);
    void SelectAssets(HashSet<string> ids, bool revealMissing);
}

public partial class DialogBase : ObservableObject
{
    public event Action? CloseRequested;
    protected void Close() => CloseRequested?.Invoke();

    /// <summary>"Close" / "Back" on a result page: leaves without doing anything.</summary>
    [RelayCommand] private void Dismiss() => Close();
}

public partial class OrganiseViewModel : DialogBase
{
    private readonly MainViewModel _main;
    private readonly OrganisePlan _plan;

    private readonly Func<OrganisePlan, Task>? _apply;

    public OrganiseViewModel(MainViewModel main, OrganisePlan plan, Func<OrganisePlan, Task>? apply = null, string? heading = null, string? intro = null)
    {
        _main = main; _plan = plan; _apply = apply;
        Heading = heading ?? "Proposed tidy-up";
        Intro = intro ?? "Nothing has moved yet. Each pack goes to Domain / Vendor / Pack / type folder, the same layout Unity packs use. Untick anything you want left alone. Every move is logged and Undo puts it all back. Nothing is deleted.";
        foreach (var m in plan.Moves.OrderBy(m => m.From, AssetLibrarian.Core.Preview.NaturalOrder.Instance)) Moves.Add(new PlannedMoveItem(m));
        Skipped = string.Join('\n', plan.Skipped.Select(s => $"{s.Path}: {s.Reason}"));
        Archives = plan.ArchivesToExtract;
        Summary = $"{plan.Moves.Count:N0} files would move. {plan.Skipped.Count} left where they are. {plan.ArchivesToExtract.Count} zip(s) not extracted yet.";
    }

    public ObservableCollection<PlannedMoveItem> Moves { get; } = new();
    public IReadOnlyList<string> SortChoices { get; } = new[] { "From A to Z", "To A to Z", "File name A to Z", "Unticked first" };
    [ObservableProperty] private string _sortBy = "From A to Z";
    partial void OnSortByChanged(string value)
    {
        var n = AssetLibrarian.Core.Preview.NaturalOrder.Instance;
        var order = (value switch
        {
            "To A to Z" => Moves.OrderBy(m => m.To, n),
            "File name A to Z" => Moves.OrderBy(m => System.IO.Path.GetFileName(m.From), n),
            "Unticked first" => Moves.OrderBy(m => m.Include).ThenBy(m => m.From, n),
            _ => Moves.OrderBy(m => m.From, n),
        }).ToList();
        Moves.Clear(); foreach (var m in order) Moves.Add(m);
    }
    public string Heading { get; }
    public string Intro { get; }
    public string Skipped { get; }
    public List<string> Archives { get; }
    public string Summary { get; }
    public bool HasArchives => Archives.Count > 0;
    public string ArchivesText => $"Extract {Archives.Count} zip(s) first";

    [RelayCommand] private void TickAll() { foreach (var m in Moves) m.Include = true; }
    [RelayCommand] private void UntickAll() { foreach (var m in Moves) m.Include = false; }

    [RelayCommand]
    private async Task Apply()
    {
        Close();
        if (_apply != null) await _apply(_plan); else await _main.ApplyPlan(_plan);
    }

    [RelayCommand]
    private async Task ExtractFirst()
    {
        Close();
        await _main.ExtractArchives(Archives);
    }
}

public partial class DuplicatesViewModel : DialogBase
{
    private readonly MainViewModel _main;
    private readonly List<DuplicateGroup> _groups;

    public DuplicatesViewModel(MainViewModel main, List<DuplicateGroup> groups, List<PackOverlap> overlaps, List<SharedPackageContent> shared)
    {
        _main = main; _groups = groups;
        Overlaps = overlaps.Select(o => $"{o.A.Name}  ↔  {o.B.Name}\n{o.Recommendation}").ToList();
        Shared = shared.Take(50).Select(s => $"{s.InnerFolder}: {s.Files:N0} files ({CatalogueExporter.Bytes(s.Bytes)}) repeated in {s.Packages.Count} packages. Unity only needs it once.").ToList();
        FillGroups();
        long wasted = groups.Sum(g => g.WastedBytes);
        Summary = $"{groups.Count:N0} sets of identical files ({CatalogueExporter.Bytes(wasted)} could be freed by keeping one loose copy of each). " +
                  $"{overlaps.Count} pack pairs overlap. Nothing has been changed.";
    }

    public string Summary { get; }
    public List<string> Overlaps { get; }
    public List<string> Shared { get; }
    public ObservableCollection<string> Groups { get; } = new();
    /// <summary>Biggest saving first by default: the point of this list is what frees the most space.</summary>
    public IReadOnlyList<string> SortChoices { get; } = new[] { "Most space freed first", "Name A to Z", "Most copies first" };
    [ObservableProperty] private string _sortBy = "Most space freed first";
    partial void OnSortByChanged(string value) => FillGroups();

    private void FillGroups()
    {
        var n = AssetLibrarian.Core.Preview.NaturalOrder.Instance;
        var order = SortBy switch
        {
            "Name A to Z" => _groups.OrderBy(g => g.Members.Select(m => m.DisplayPath).Min(n) ?? "", n),
            "Most copies first" => _groups.OrderByDescending(g => g.Members.Count).ThenByDescending(g => g.WastedBytes),
            _ => _groups.OrderByDescending(g => g.WastedBytes),
        };
        Groups.Clear();
        foreach (var g in order.Take(2000))
            Groups.Add($"{CatalogueExporter.Bytes(g.Size)} × {g.Members.Count}:\n  " + string.Join("\n  ", g.Members.Select(m => m.DisplayPath).Order(n)));
    }

    /// <summary>Builds a delete list proposing every loose copy except one per group. You still tick each one.</summary>
    [RelayCommand]
    private async Task ProposeDeletes()
    {
        var candidates = new List<DeleteCandidate>();
        foreach (var g in _groups)
        {
            var loose = g.Members.Where(m => !m.IsInContainer).ToList();
            if (loose.Count < 2) continue;
            // Keep the copy that's already organised, else the shortest path.
            var keep = loose.OrderBy(m => m.Path.StartsWith(PackDetector.InboxFolder) ? 1 : 0)
                .ThenBy(m => PackDetector.Domains.Contains(m.Path.Split('/')[0]) ? 0 : 1)
                .ThenBy(m => m.Path.Length).First();
            foreach (var m in loose.Where(m => m != keep))
                candidates.Add(new DeleteCandidate { Path = m.Path, Reason = "identical to " + keep.Path, Size = m.Size, Status = DeleteCandidateStatus.Ready });
        }
        Close();
        await _main.ReviewDeletes(candidates, "duplicate finder");
    }
}

public partial class DeleteReviewViewModel : DialogBase
{
    private readonly MainViewModel _main;

    public DeleteReviewViewModel(MainViewModel main, List<DeleteCandidate> candidates, string source)
    {
        _main = main;
        foreach (var c in candidates.OrderBy(c => c.Path, AssetLibrarian.Core.Preview.NaturalOrder.Instance)) Items.Add(new DeleteItem(c));
        foreach (var i in Items) i.PropertyChanged += (_, _) => Recount();
        Source = source;
        var (files, bytes) = main.Paths == null ? (0, 0L) : Quarantine.QuarantineContents(main.Paths);
        QuarantineText = $"_ToDelete currently holds {files:N0} file(s), {CatalogueExporter.Bytes(bytes)}.";
        Recount();
    }

    public ObservableCollection<DeleteItem> Items { get; } = new();
    public IReadOnlyList<string> SortChoices { get; } = new[] { "Name A to Z", "Name Z to A", "Size (largest first)", "Ticked first" };
    [ObservableProperty] private string _sortBy = "Name A to Z";
    partial void OnSortByChanged(string value)
    {
        var n = AssetLibrarian.Core.Preview.NaturalOrder.Instance;
        var order = (value switch
        {
            "Name Z to A" => Items.OrderByDescending(i => i.Path, n),
            "Size (largest first)" => Items.OrderByDescending(i => i.Candidate.Size),
            "Ticked first" => Items.OrderByDescending(i => i.Approved).ThenBy(i => i.Path, n),
            _ => Items.OrderBy(i => i.Path, n),
        }).ToList();
        Items.Clear(); foreach (var i in order) Items.Add(i);
    }
    public string Source { get; }
    public string QuarantineText { get; }
    [ObservableProperty] private string _tickedText = "";
    [ObservableProperty] private string _confirmWord = "";

    private void Recount()
    {
        var t = Items.Where(i => i.Approved && i.CanTick).ToList();
        TickedText = $"{t.Count} of {Items.Count(i => i.CanTick)} ticked ({CatalogueExporter.Bytes(t.Sum(i => i.Candidate.Size))}). Items that can't be ticked are explained on the right.";
    }

    [RelayCommand] private void TickAll() { foreach (var i in Items.Where(i => i.CanTick)) i.Approved = true; }
    [RelayCommand] private void UntickAll() { foreach (var i in Items) i.Approved = false; }

    [RelayCommand]
    private async Task MoveTicked()
    {
        var approved = Items.Where(i => i.Approved && i.CanTick).Select(i => i.Candidate).ToList();
        if (approved.Count == 0) return;
        Close();
        await _main.Quarantine_(approved);
    }

    [RelayCommand]
    private async Task EmptyQuarantine()
    {
        if (ConfirmWord != Quarantine.ConfirmWord) return;
        Close();
        await _main.EmptyQuarantine(ConfirmWord);
    }
}

public partial class SettingsViewModel : DialogBase
{
    private readonly MainViewModel _main;

    /// <summary>Opens the setup page again (libraries and Unity projects).</summary>
    [RelayCommand] private async Task OpenSetup() => await _main.RunSetup();

    public SettingsViewModel(MainViewModel main)
    {
        _main = main;
        var s = main.Settings;
        _owner = s.GitHubOwner; _repo = s.GitHubRepo; _branch = s.GitHubBranch;
        _autoSync = s.AutoSyncAfterScan; _exportBase = s.UnityExportBase; _blenderPath = s.BlenderPath ?? "";
        var found = AssetLibrarian.Core.Blender.BlendSplitter.FindBlender(s.BlenderPath);
        _blenderState = found != null ? $"Using {found}" : "Blender not found. Install it from blender.org, or paste the path to blender.exe.";
        _tokenState = s.GetToken() != null ? "A token is saved (encrypted for your Windows account)." : "No token saved yet.";
        ShowTokenExpiry();
        _themeChoice = Services.ThemeService.ThemeLabel(s.Theme);
        _accentChoice = AccentChoices.Contains(s.Accent) ? s.Accent : "Windows";
        _aiProviderChoice = s.AiProvider == AiProviders.Anthropic ? AiAnthropic : s.AiProvider == AiProviders.OpenAiCompatible ? AiOpenAi : AiNone;
        _aiEndpoint = s.AiEndpoint; _aiModel = s.AiModel;
        _aiKeyState = AppSettings.Unprotect(s.AiKeyProtected) != null ? "A key is saved (encrypted for your Windows account)." : "No key saved.";
        ShortcutsAvailable = Services.ShortcutService.Available;
        _desktopShortcut = Services.ShortcutService.Has(Services.ShortcutPlace.Desktop);
        _startMenuShortcut = Services.ShortcutService.Has(Services.ShortcutPlace.StartMenu);
    }

    // Shortcuts change straight away (installed app only).
    public bool ShortcutsAvailable { get; }
    public string ShortcutsNote => ShortcutsAvailable ? "Tick or untick: the shortcut is added or removed straight away."
        : "Only for the installed app (Setup.exe or the .msi). This copy runs from the zip.";
    [ObservableProperty] private bool _desktopShortcut;
    [ObservableProperty] private bool _startMenuShortcut;
    [ObservableProperty] private string _shortcutResult = "";
    partial void OnDesktopShortcutChanged(bool value) => ChangeShortcut(Services.ShortcutPlace.Desktop, value, "Desktop");
    partial void OnStartMenuShortcutChanged(bool value) => ChangeShortcut(Services.ShortcutPlace.StartMenu, value, "Start menu");

    private void ChangeShortcut(Services.ShortcutPlace where, bool on, string label)
    {
        var problem = Services.ShortcutService.Set(where, on);
        if (problem != null)
        {
            ShortcutResult = $"Couldn't change the {label} shortcut: {problem}";
            // Show what's really there, not the tick that failed.
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (where == Services.ShortcutPlace.Desktop) { _desktopShortcut = Services.ShortcutService.Has(where); OnPropertyChanged(nameof(DesktopShortcut)); }
                else { _startMenuShortcut = Services.ShortcutService.Has(where); OnPropertyChanged(nameof(StartMenuShortcut)); }
            });
            return;
        }
        var s = _main.Settings;
        if (where == Services.ShortcutPlace.Desktop) s.DesktopShortcut = on; else s.StartMenuShortcut = on;
        s.Save();
        ShortcutResult = $"{label} shortcut {(on ? "added" : "removed")}.";
    }

    // Appearance applies and saves straight away so you can see it change.
    public List<string> ThemeChoices { get; } = Services.ThemeService.Themes.Select(Services.ThemeService.ThemeLabel).ToList();
    public List<string> AccentChoices { get; } = Services.ThemeService.Accents.Select(a => a.Name).ToList();
    [ObservableProperty] private string _themeChoice;
    [ObservableProperty] private string _accentChoice;
    partial void OnThemeChoiceChanged(string value) => ApplyAppearance();
    partial void OnAccentChoiceChanged(string value) => ApplyAppearance();

    private void ApplyAppearance()
    {
        var s = _main.Settings;
        s.Theme = Services.ThemeService.Themes.FirstOrDefault(t => Services.ThemeService.ThemeLabel(t) == ThemeChoice) ?? "System";
        s.Accent = AccentChoice ?? "Windows";
        Services.ThemeService.Apply(s.Theme, s.Accent);
        s.Save();
    }

    [ObservableProperty] private string _owner;
    [ObservableProperty] private string _repo;
    [ObservableProperty] private string _branch;
    [ObservableProperty] private string _newToken = "";
    [ObservableProperty] private bool _autoSync;
    [ObservableProperty] private string _exportBase;
    [ObservableProperty] private string _tokenState;
    [ObservableProperty] private string _testResult = "";
    /// <summary>When the saved token expires, as GitHub last reported it.</summary>
    [ObservableProperty] private string _tokenExpiryText = "";
    /// <summary>True when the token has expired or runs out within a week (shown in red).</summary>
    [ObservableProperty] private bool _tokenExpiryWarning;
    [ObservableProperty] private bool _hasSavedToken;

    private void ShowTokenExpiry()
    {
        var s = _main.Settings;
        HasSavedToken = s.GitHubTokenProtected != null;
        var now = DateTimeOffset.Now;
        TokenExpiryText = HasSavedToken ? TokenExpiry.Describe(s.GitHubTokenHealth, s.GitHubTokenExpires, now) : "";
        TokenExpiryWarning = HasSavedToken && TokenExpiry.NeedsAttention(s.GitHubTokenHealth, s.GitHubTokenExpires, now);
    }

    [RelayCommand]
    private void OpenTokenList()
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(MainViewModel.TokenListUrl) { UseShellExecute = true }); }
        catch (Exception e) { TestResult = "Couldn't open the browser: " + e.Message; }
    }
    [ObservableProperty] private string _blenderPath;
    [ObservableProperty] private string _blenderState;

    [RelayCommand]
    private async Task Test()
    {
        var token = NewToken.Length > 0 ? NewToken.Trim() : _main.Settings.GetToken();
        if (token == null) { TestResult = "Paste a token first."; return; }
        TestResult = "Checking...";
        try
        {
            var check = await new GitHubSync("", "", Branch, token).CheckTokenAsync();
            var (login, problem) = (check.Login, check.Problem);
            var expiry = TokenExpiry.Describe(check.Health, check.Expires, DateTimeOffset.Now);
            if (NewToken.Trim().Length == 0)
            {
                // Testing the saved token: keep what GitHub said so the expiry line and warnings are current.
                _main.Settings.RecordTokenStatus(check.Health, check.Expires);
                _main.Settings.Save();
                ShowTokenExpiry();
            }
            if (problem != null) { TestResult = problem; return; }
            if (Owner.Trim().Length == 0 && login != null) Owner = login;
            // Every repo the catalogue would go to: the master repo (optional) and each project's own repo.
            var repos = new List<(string Owner, string Repo)>();
            if (Owner.Trim().Length > 0 && Repo.Trim().Length > 0) repos.Add((Owner.Trim(), Repo.Trim()));
            foreach (var p in _main.Settings.Projects.Where(p => p.InCatalogue))
                if (AssetLibrarian.Core.Sync.CatalogueTargets.Split(p.CatalogueRepo) is { } r && !repos.Contains(r)) repos.Add(r);
            if (repos.Count == 0)
            {
                TestResult = $"The token works (account {login}). {expiry} No repos to upload to yet: add a master repo here, or a repo for a project on the Projects page.";
                return;
            }
            var lines = new List<string> { $"The token works (account {login}). {expiry}" };
            foreach (var (o, r) in repos)
                lines.Add($"{o}/{r}: " + (await new GitHubSync(o, r, Branch, token).CheckAsync() ?? "OK, the token can write to it."));
            TestResult = string.Join("\n", lines);
        }
        catch (Exception ex) { TestResult = "Couldn't reach GitHub: " + ex.Message; }
    }

    partial void OnNewTokenChanged(string value) =>
        TokenState = value.Trim().Length > 0 ? "New token typed: click Save to keep it (encrypted for your Windows account)."
            : _main.Settings.GetToken() != null ? "A token is saved (encrypted for your Windows account)." : "No token saved yet.";

    [RelayCommand]
    private async Task CreateRepo()
    {
        var token = NewToken.Length > 0 ? NewToken.Trim() : _main.Settings.GetToken();
        if (token == null) { TestResult = "Paste a token first."; return; }
        if (Owner.Trim().Length == 0 || Repo.Trim().Length == 0) { TestResult = "Fill in your GitHub account and a name for the repo first."; return; }
        TestResult = "Creating...";
        try { TestResult = await new GitHubSync(Owner.Trim(), Repo.Trim(), Branch.Trim(), token).CreateRepoAsync() ?? $"Made {Owner.Trim()}/{Repo.Trim()} (private). If your token only covers selected repos, add this one to it. Then Test and Save."; }
        catch (Exception ex) { TestResult = "Couldn't reach GitHub: " + ex.Message; }
    }

    [RelayCommand]
    private void Save()
    {
        var s = _main.Settings;
        s.GitHubOwner = Owner.Trim(); s.GitHubRepo = Repo.Trim(); s.GitHubBranch = Branch.Trim();
        s.AutoSyncAfterScan = AutoSync; s.UnityExportBase = ExportBase.Trim().TrimEnd('/');
        s.BlenderPath = BlenderPath.Trim().Trim('"') is { Length: > 0 } bp ? bp : null;
        var newToken = NewToken.Trim().Length > 0;
        if (newToken) s.SetToken(NewToken);
        s.AiProvider = AiProviderId; s.AiEndpoint = AiEndpoint.Trim(); s.AiModel = AiModel.Trim();
        if (NewAiKey.Trim().Length > 0) s.AiKeyProtected = AppSettings.Protect(NewAiKey);
        s.Save();
        _main.RefreshSmartTagCard();
        // Learn the new token's expiry date in the background (warns if it's already close).
        if (newToken) _ = _main.CheckTokenAsync();
        Close();
    }

    // ---------- Smart Tagging's AI service (the user's own) ----------

    private const string AiNone = "None (rules only)";
    private const string AiOpenAi = "OpenAI-compatible";
    private const string AiAnthropic = "Anthropic (Messages API)";
    public List<string> AiProviderChoices { get; } = new() { AiNone, AiOpenAi, AiAnthropic };
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(AiOn), nameof(AiEndpointHint), nameof(AiEndpointWatermark))] private string _aiProviderChoice;
    [ObservableProperty] private string _aiEndpoint;
    [ObservableProperty] private string _aiModel;
    [ObservableProperty] private string _newAiKey = "";
    [ObservableProperty] private string _aiKeyState;
    [ObservableProperty] private string _aiTestResult = "";
    public bool AiOn => AiProviderChoice != AiNone;
    public string AiEndpointHint => AiProviderChoice == AiAnthropic ? "Leave empty for Anthropic's standard address." : "Your service's base URL, usually ending in /v1.";
    public string AiEndpointWatermark => AiProviderChoice == AiAnthropic ? AiProviders.AnthropicUrl : "e.g. http://localhost:11434/v1";
    private string AiProviderId => AiProviderChoice == AiAnthropic ? AiProviders.Anthropic : AiProviderChoice == AiOpenAi ? AiProviders.OpenAiCompatible : "";

    [RelayCommand]
    private async Task TestAi()
    {
        var key = NewAiKey.Trim().Length > 0 ? NewAiKey.Trim() : AppSettings.Unprotect(_main.Settings.AiKeyProtected);
        var cfg = new AiServiceSettings(AiProviderId, AiEndpoint.Trim(), AiModel.Trim(), key);
        AiTestResult = "Checking...";
        AiTestResult = await new SmartTagAi(cfg).TestAsync() ?? "It works. Click Save to keep these settings.";
    }

    [RelayCommand]
    private void ForgetAiKey()
    {
        _main.Settings.AiKeyProtected = null;
        _main.Settings.Save();
        NewAiKey = "";
        AiKeyState = "Key removed.";
    }

    [RelayCommand]
    private void ForgetToken()
    {
        _main.Settings.SetToken(null);
        _main.Settings.Save();
        TokenState = "Token removed.";
        ShowTokenExpiry();
    }
}
