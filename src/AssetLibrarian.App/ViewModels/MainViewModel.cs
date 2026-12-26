using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetLibrarian.App.Services;
using AssetLibrarian.Core.Export;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using AssetLibrarian.Core.Preview;
using AssetLibrarian.Core.Scanning;
using AssetLibrarian.Core.Sync;

namespace AssetLibrarian.App.ViewModels;

public partial class MainViewModel : ObservableObject
{
    public const int MaxListed = 20000;
    public const int MaxTiles = 1500;

    public AppSettings Settings { get; private set; } = new();
    /// <summary>The one open library. Null while "All libraries" is shown (tools that change files need one library).</summary>
    public LibraryPaths? Paths { get; private set; }
    public Catalogue? Catalogue { get; private set; }
    private RelationFinder? _relations => _views.Count == 1 ? _views[0].Relations : null;
    private readonly List<LibraryView> _views = new();
    private LibraryView? Single => Paths == null ? null : _views.FirstOrDefault();
    private CancellationTokenSource? _cts;
    private readonly AudioPlayer _audio = new();
    private readonly SemaphoreSlim _thumbGate = new(2);
    /// <summary>The 3D preview, the same one the Import review and package listings use.</summary>
    public ModelViewer Viewer { get; } = new();

    /// <summary>"v0.1.42": the release this build came from (local builds show v0.1.0).</summary>
    public string AppVersion => Version;
    public static string Version { get; } = "v" + ((System.Reflection.AssemblyInformationalVersionAttribute?)Attribute.GetCustomAttribute(
        typeof(MainViewModel).Assembly, typeof(System.Reflection.AssemblyInformationalVersionAttribute)))?.InformationalVersion.Split('+')[0];

    /// <summary>Set by the window: opens dialogs and pickers.</summary>
    public IUiHost? Ui { get; set; }

    public ObservableCollection<PackItem> Packs { get; } = new();
    public BulkCollection<AssetItem> Assets { get; } = new();
    public ObservableCollection<AssetItem> Related { get; } = new();
    public List<string> KindFilters { get; } = new[] { "All kinds" }.Concat(Enum.GetNames<AssetKind>().Where(n => n != "Other").Order()).Append("Other").ToList();
    public List<AssetItem> Selection { get; } = new();

    [ObservableProperty] private string _libraryRoot = "(no library chosen)";
    [ObservableProperty] private string _status = "Choose your asset library folder to start.";
    [ObservableProperty] private double _progress;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isIndeterminate;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _selectedKind = "All kinds";
    [ObservableProperty] private bool _showTiles;
    [ObservableProperty] private string _packFilter = "";
    [ObservableProperty] private PackItem? _selectedPack;
    [ObservableProperty] private AssetItem? _current;
    [ObservableProperty] private Bitmap? _previewImage;
    [ObservableProperty] private string? _previewText;
    [ObservableProperty] private string _details = "";
    [ObservableProperty] private string _relatedNotes = "";
    [ObservableProperty] private bool _isModelPreview;
    [ObservableProperty] private bool _isAudioPreview;
    [ObservableProperty] private bool _isPlaying;
    [ObservableProperty] private string _resultCount = "";
    [ObservableProperty] private string _selectionText = "";
    [ObservableProperty] private string _unityProjectText = "(none)";
    /// <summary>True on the Source page: the same browser, listing only source files (.blend, .psd, _Source folders...).
    /// False on the Library page, which leaves them out.</summary>
    [ObservableProperty] private bool _sourceMode;

    // Libraries
    public ObservableCollection<LibraryChoice> LibraryChoices { get; } = new();
    [ObservableProperty] private LibraryChoice? _selectedLibrary;
    private bool _switchingLibrary;
    // Tags for the selected asset
    [ObservableProperty] private string _editTags = "";
    [ObservableProperty] private string _suggestedTags = "";

    // Pack editor
    [ObservableProperty] private bool _packEditable;
    [ObservableProperty] private string _editName = "";
    [ObservableProperty] private string _editVendor = "";
    [ObservableProperty] private string _editLicence = "";
    [ObservableProperty] private string _editDomain = "";
    [ObservableProperty] private string _editNotes = "";
    [ObservableProperty] private bool _editSourceOnly;
    public string[] Domains => PackDetector.Domains;

    public void Initialise()
    {
        Settings = AppSettings.Load();
        ThemeService.Apply(Settings.Theme, Settings.Accent);
        ShortcutService.ApplySaved(Settings.DesktopShortcut, Settings.StartMenuShortcut);
        UnityProjectText = Settings.UnityProject ?? "(none)";
        RefreshProjectChoices();
        _audio.Stopped += () => Dispatcher.UIThread.Post(() => IsPlaying = false);
        // Loaded in the background, so the window shows straight away (a big library takes seconds to read).
        if (Settings.ViewAllLibraries && Settings.Libraries.Count > 1) _ = OpenAllLibrariesAsync();
        else if (Settings.LibraryRoot != null && Directory.Exists(Settings.LibraryRoot)) _ = OpenLibraryAsync(Settings.LibraryRoot);
        else RefreshLibraryChoices();
    }

    // ---------- First-run setup ----------

    /// <summary>Shown on first start (and from Settings): libraries, Unity projects, what to do first.</summary>
    [RelayCommand]
    public async Task RunSetup()
    {
        if (Ui == null) return;
        // A library still opening (at start-up) is waited for, so setup isn't refused on first run.
        if (_opening is { } opening) await opening;
        // Setup can switch the open library, which must not happen under a running scan, import or tidy-up.
        if (IsBusy) { Status = "Wait for the current job to finish (or cancel it), then open setup."; return; }
        await Ui.ShowSetup(new SetupViewModel(this));
    }

    /// <summary>Called by the setup page after it saved the settings.</summary>
    /// <param name="importInto">For "import": the library to import into. It opens without becoming the main library.</param>
    public async Task FinishSetup(string next, string? importInto = null)
    {
        if (IsBusy) { Status = "Setup saved. It takes effect when the current job finishes; restart the app if the library doesn't switch."; return; }
        UnityProjectText = Settings.UnityProject ?? "(none)";
        RefreshProjectChoices();
        // Only the library that will be used is opened (it used to read the main library, then the import one as well),
        // and in the background, so the window doesn't freeze.
        bool other = importInto != null && Directory.Exists(importInto)
                     && (Settings.LibraryRoot == null || !AppSettings.SamePath(importInto, Settings.LibraryRoot));
        var open = other ? importInto : Settings.LibraryRoot;
        if (open != null) { if (!await OpenLibraryAsync(open, makeMain: !other)) return; }
        else { ResetOpenPacks(); _views.Clear(); Paths = null; Catalogue = null; RefreshLibraryChoices(); AfterCatalogueChanged(); }
        switch (next)
        {
            case "import":
                Ui?.Navigate("import");
                Status = "Setup saved. Click Import… to pick the archives or downloads to bring in.";
                // Straight on to the import: the scan pop-up first if this library was never scanned, then the file picker.
                // Posted so the setup page closes first.
                if (Paths != null) Dispatcher.UIThread.Post(() => _ = ImportFilesCommand.ExecuteAsync(null));
                break;
            case "scan": Ui?.Navigate("library"); if (Catalogue == null) ScanCommand.Execute(null); break;
            default: Ui?.Navigate("library"); break;
        }
    }

    private void RefreshLibraryChoices()
    {
        _switchingLibrary = true;
        LibraryChoices.Clear();
        foreach (var l in Settings.Libraries) LibraryChoices.Add(new LibraryChoice(l, l.Name));
        if (Settings.Libraries.Count > 1) LibraryChoices.Add(new LibraryChoice(null, $"All libraries ({Settings.Libraries.Count})"));
        SelectedLibrary = Paths == null && _views.Count > 1 ? LibraryChoices.LastOrDefault()
            : LibraryChoices.FirstOrDefault(c => c.Entry != null && Paths != null && AppSettings.SamePath(c.Entry.Root, Paths.Root));
        _switchingLibrary = false;
    }

    partial void OnSelectedLibraryChanged(LibraryChoice? value)
    {
        if (_switchingLibrary || value == null) return;
        if (IsBusy) { Dispatcher.UIThread.Post(RefreshLibraryChoices); return; } // the menu goes back to the open library
        if (value.Entry == null) _ = OpenAllLibrariesAsync();
        else _ = OpenLibraryAsync(value.Entry.Root);
    }

    private static LibraryView LoadView(LibraryEntry e, Action<string>? onError = null)
    {
        var v = new LibraryView(e);
        try
        {
            v.Catalogue = Directory.Exists(e.Root) ? CatalogueStore.Load(v.Paths) : null;
            // Catalogues saved by older versions can split one pack into several (folder, .unitypackage, source zip).
            v.Catalogue?.RekeyPacks();
        }
        catch (Exception ex) { onError?.Invoke($"Couldn't read the saved catalogue of {e.Name} ({ex.Message}). Scan it again."); }
        v.Rebuild();
        return v;
    }

    /// <param name="makeMain">False opens it for now only: the main library (the one the app opens with) stays as it was.</param>
    public void OpenLibrary(string root, bool makeMain = true)
    {
        var entry = ChooseLibraryEntry(root, makeMain);
        ++_openVersion; // a library still loading in the background is no longer wanted
        string? error = null;
        ShowLibrary(entry, LoadView(entry, e => error = e), error);
    }

    /// <summary>Like <see cref="OpenLibrary"/>, but reads the catalogue in the background (seconds on a big library) while the
    /// window stays usable, with "Opening..." and Cancel in the status bar. False when it was cancelled or overtaken.</summary>
    public async Task<bool> OpenLibraryAsync(string root, bool makeMain = true)
    {
        if (IsBusy) { Status = "Wait for the current job to finish (or cancel it), then pick the library again."; RefreshLibraryChoices(); return false; }
        var entry = Settings.AddLibrary(root);
        string? error = null;
        var view = await LoadInBackground($"Opening {entry.Name}", () => LoadView(entry, e => error = e));
        if (view == null) return false;
        ChooseLibraryEntry(root, makeMain); // only now: a cancelled open leaves the settings as they were
        ShowLibrary(entry, view, error);
        return true;
    }

    private LibraryEntry ChooseLibraryEntry(string root, bool makeMain)
    {
        var entry = Settings.AddLibrary(root);
        if (makeMain || Settings.LibraryRoot == null) Settings.LibraryRoot = entry.Root;
        Settings.ViewAllLibraries = false;
        Settings.Save();
        return entry;
    }

    private void ShowLibrary(LibraryEntry entry, LibraryView view, string? error)
    {
        ResetOpenPacks(); _views.Clear();
        _views.Add(view);
        Paths = view.Paths;
        Catalogue = view.Catalogue;
        LibraryRoot = Paths.Root;
        RefreshLibraryChoices();
        AfterCatalogueChanged(rebuilt: true);
        Status = error ?? (Catalogue == null
            ? $"Library '{entry.Name}' chosen. Click Scan to index it (the first scan reads every .unitypackage once, later scans are quick)."
            : $"{entry.Name}: {Catalogue.Assets.Count:N0} items in {Catalogue.Packs.Count} packs. Last scan {Catalogue.LastScanUtc.ToLocalTime():g}.");
    }

    /// <summary>Shows every library together. Browsing, previews and projects work; tools that move files need one library.</summary>
    public void OpenAllLibraries()
    {
        Settings.ViewAllLibraries = true;
        Settings.Save();
        ++_openVersion;
        string? error = null;
        ShowAllLibraries(Settings.Libraries.Select(e => LoadView(e, err => error = err)).ToList(), error);
    }

    public async Task<bool> OpenAllLibrariesAsync()
    {
        if (IsBusy) { Status = "Wait for the current job to finish (or cancel it), then pick the library again."; RefreshLibraryChoices(); return false; }
        var entries = Settings.Libraries.ToList();
        string? error = null;
        var views = await LoadInBackground($"Opening all {entries.Count} libraries",
            () => entries.AsParallel().AsOrdered().Select(e => LoadView(e, err => error = err)).ToList());
        if (views == null) return false;
        Settings.ViewAllLibraries = true;
        Settings.Save();
        ShowAllLibraries(views, error);
        return true;
    }

    private void ShowAllLibraries(List<LibraryView> views, string? error)
    {
        ResetOpenPacks(); _views.Clear();
        _views.AddRange(views);
        foreach (var v in _views) v.ShowName = true;
        Paths = null; Catalogue = null;
        LibraryRoot = string.Join("  ·  ", Settings.Libraries.Select(l => l.Root));
        RefreshLibraryChoices();
        AfterCatalogueChanged(rebuilt: true);
        Status = error ?? $"All {_views.Count} libraries: {_views.Sum(v => v.Catalogue?.Assets.Count ?? 0):N0} items. Pick one library to tidy, import or split.";
    }

    private int _openVersion;
    /// <summary>True while a library is read in the background (the empty list says so instead of "Nothing to show").</summary>
    [ObservableProperty] private bool _isOpeningLibrary;
    /// <summary>The library read running in the background, if any.</summary>
    private Task? _opening;

    /// <summary>
    /// Reads a library off the UI thread, with the status bar's progress bar and Cancel showing (this is a real wait on a
    /// big library, not a cover for lag). Null when cancelled, or when another library was picked meanwhile.
    /// </summary>
    private async Task<T?> LoadInBackground<T>(string what, Func<T> load) where T : class
    {
        var version = ++_openVersion;
        _pendingWork++;
        IsBusy = true;
        IsIndeterminate = true;
        Progress = 0;
        Status = what + "...";
        var cts = _cts = new CancellationTokenSource();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _opening = done.Task;
        IsOpeningLibrary = true;
        try
        {
            // Cancel stops the wait at once; the read finishes on its own in the background and is thrown away.
            var result = await Task.Run(load).WaitAsync(cts.Token);
            return version == _openVersion ? result : null;
        }
        catch (OperationCanceledException)
        {
            if (version == _openVersion) Status = what + " cancelled. The library that was open stays open.";
            return null;
        }
        catch (Exception ex)
        {
            if (version == _openVersion) Status = what + " failed: " + ex.Message;
            return null;
        }
        finally
        {
            _pendingWork--;
            if (ReferenceEquals(_opening, done.Task)) { _opening = null; IsOpeningLibrary = false; }
            done.SetResult(); // anyone waiting carries on after this library is shown
            if (ReferenceEquals(_cts, cts)) { _cts = null; IsBusy = false; IsIndeterminate = false; }
            cts.Dispose();
            if (version == _openVersion) RefreshLibraryChoices(); // a cancelled pick shows the open library again
        }
    }

    [RelayCommand]
    private async Task AddLibrary()
    {
        if (Ui == null) return;
        var folder = await Ui.PickFolder("Choose another asset library folder (an existing one, or an empty folder for a new library)");
        if (folder == null) return;
        OpenLibrary(folder);
    }

    [RelayCommand]
    private void RemoveLibraryFromList()
    {
        if (Paths == null) { Status = "Pick the library to remove from the list first."; return; }
        var e = Settings.Libraries.FirstOrDefault(l => AppSettings.SamePath(l.Root, Paths.Root));
        if (e == null) return;
        Settings.Libraries.Remove(e);
        Settings.Save();
        Status = $"Removed '{e.Name}' from the list. Nothing on disk was touched; add it again any time.";
        if (Settings.Libraries.Count > 0) OpenLibrary(Settings.Libraries[0].Root);
        else { ResetOpenPacks(); _views.Clear(); Paths = null; Catalogue = null; LibraryRoot = "(no library chosen)"; Settings.LibraryRoot = null; Settings.Save(); RefreshLibraryChoices(); AfterCatalogueChanged(); }
    }

    /// <summary>
    /// Importing needs the library scanned first (it checks for packs already there and where things go). When it isn't,
    /// a pop-up offers to scan it now (only this library, or every library) and the import carries on afterwards.
    /// True when the library is ready.
    /// </summary>
    public async Task<bool> ReadyForImport()
    {
        if (Paths != null && Catalogue != null) return true;
        if (Paths == null || Ui == null || IsBusy) return NeedOneLibrary();
        var name = Settings.Libraries.FirstOrDefault(l => AppSettings.SamePath(l.Root, Paths.Root))?.Name ?? Path.GetFileName(Paths.Root.TrimEnd('\\', '/'));
        int others = Settings.Libraries.Count(l => !AppSettings.SamePath(l.Root, Paths.Root) && Directory.Exists(l.Root));
        var message = $"Before you can import, the app needs to scan {name} once, so it knows what's already there and where new packs go. " +
                      "Scanning only reads your files; nothing is moved or changed. The first scan can take a few minutes on a big library.";
        if (others > 0)
            message += $"\n\n'Scan this library' scans {name} only, so you can start importing sooner. " +
                       $"'Scan all libraries' also rescans your other {(others == 1 ? "library" : $"{others} libraries")}" +
                       (Settings.AutoSyncAfterScan && Settings.GetToken() != null ? " and then uploads the AI catalogue." : ".");
        var choice = await Ui.Choose("Scan your library first", message,
            others > 0 ? "Scan this library" : "Scan now", others > 0 ? "Scan all libraries" : null, "Not now");
        if (choice == 0) { Status = "Import needs a scanned library. Click Scan on the Library page (or Import… again) when you're ready."; return false; }
        if (choice == 2) await ScanEveryLibrary();
        else await ScanCore(syncAfter: false); // the catalogue upload runs after the import's own scan instead
        if (Catalogue == null) return false;
        Status = $"{name} scanned. " + Status;
        return true;
    }

    /// <summary>Tools that move or change files work on one library at a time.</summary>
    private bool NeedOneLibrary()
    {
        if (Paths != null && Catalogue != null) return true;
        Status = _views.Count > 1 ? "Pick one library (not All libraries) from the library menu to do this." : "Scan first.";
        return false;
    }

    /// <param name="rebuilt">True when the view was just loaded (and so already worked out its relations and groups).</param>
    private void AfterCatalogueChanged(bool rebuilt = false)
    {
        if (!rebuilt && Single is { } v) { v.Catalogue = Catalogue; v.Rebuild(); }
        RefreshPacks(filter: false);
        ApplyFilter();
        RefreshSmartTagCard();
    }

    // ---------- Library and scanning ----------

    [RelayCommand]
    private async Task ChooseLibrary()
    {
        if (Ui == null) return;
        var folder = await Ui.PickFolder("Choose your asset library folder");
        if (folder == null) return;
        Settings.LibraryRoot = folder;
        Settings.Save();
        OpenLibrary(folder);
    }

    [RelayCommand]
    private Task Scan() => ScanCore(syncAfter: true);

    /// <param name="syncAfter">Upload the AI catalogue afterwards (when that's switched on in Settings).</param>
    private async Task ScanCore(bool syncAfter)
    {
        if (Paths == null && _views.Count > 1)
        {
            await RunBusy("Scanning all libraries", async ct =>
            {
                foreach (var v in _views)
                {
                    if (!Directory.Exists(v.Paths.Root)) continue;
                    var previous = v.Catalogue;
                    v.Catalogue = await Task.Run(() => new Scanner(v.Paths.Root).Scan(previous, MakeProgress(), ct), ct);
                    await Task.Run(() => CatalogueStore.Save(v.Paths, v.Catalogue!), ct);
                    v.Rebuild();
                }
                AfterCatalogueChanged();
                Status = $"Scanned {_views.Count} libraries: {_views.Sum(v => v.Catalogue?.Assets.Count ?? 0):N0} items.";
            });
            return;
        }
        if (Paths == null) { await ChooseLibrary(); if (Paths == null) return; }
        await RunBusy("Scanning", async ct =>
        {
            var progress = MakeProgress();
            var previous = Catalogue;
            var cat = await Task.Run(() => new Scanner(Paths!.Root).Scan(previous, progress, ct), ct);
            await Task.Run(() => CatalogueStore.Save(Paths!, cat), ct);
            Catalogue = cat;
            AfterCatalogueChanged();
            Status = $"Scan done: {cat.Assets.Count(a => !a.IsInContainer):N0} files, {cat.Assets.Count(a => a.IsInContainer):N0} items inside packages, {cat.Packs.Count} packs.";
            if (syncAfter && Settings.AutoSyncAfterScan && Settings.GetToken() != null) await SyncCore(ct, quiet: true);
        });
    }

    /// <summary>
    /// Scans every library in the list one by one (the open one included), then uploads the AI catalogue once.
    /// Used by "Scan all libraries" in the scan-before-import pop-up, while one library is open.
    /// </summary>
    private async Task ScanEveryLibrary()
    {
        if (Paths == null) { await ScanCore(syncAfter: true); return; }
        var current = Paths;
        await RunBusy("Scanning all libraries", async ct =>
        {
            var list = Settings.Libraries.Where(l => Directory.Exists(l.Root)).ToList();
            int i = 0;
            foreach (var e in list)
            {
                i++;
                bool open = AppSettings.SamePath(e.Root, current.Root);
                var paths = open ? current : new LibraryPaths(e.Root);
                var previous = open ? Catalogue : await Task.Run(() => LoadView(e).Catalogue, ct);
                var cat = await Task.Run(() => new Scanner(e.Root).Scan(previous, MakeProgress($"{e.Name} ({i} of {list.Count}): "), ct), ct);
                await Task.Run(() => CatalogueStore.Save(paths, cat), ct);
                if (open) { Catalogue = cat; AfterCatalogueChanged(); }
            }
            Status = $"Scanned {list.Count} libraries.";
            if (Settings.AutoSyncAfterScan && Settings.GetToken() != null) await SyncCore(ct, quiet: true);
        });
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    internal async Task RunBusy(string what, Func<CancellationToken, Task> work)
    {
        if (IsBusy) return;
        IsBusy = true;
        IsIndeterminate = true;
        Progress = 0;
        Status = what + "...";
        _cts = new CancellationTokenSource();
        try { await work(_cts.Token); }
        catch (OperationCanceledException) { Status = what + " cancelled. Nothing was half-done: finished steps are saved and undoable."; }
        catch (Exception ex) { Status = what + " failed: " + ex.Message; Debug.WriteLine(ex); }
        finally
        {
            IsBusy = false;
            IsIndeterminate = false;
            Progress = 0;
            _cts.Dispose();
            _cts = null;
        }
    }

    private IProgress<ScanProgress> MakeProgress(string prefix = "")
    {
        var last = DateTime.MinValue;
        return new Progress<ScanProgress>(p =>
        {
            if ((DateTime.Now - last).TotalMilliseconds < 100 && p.Done != p.Total) return;
            last = DateTime.Now;
            IsIndeterminate = p.Total == 0;
            Progress = p.Total == 0 ? 0 : 100.0 * p.Done / p.Total;
            Status = prefix + (p.Total == 0 ? $"{p.Stage}..." : $"{p.Stage} {p.Done:N0}/{p.Total:N0}: {p.Current}");
        });
    }

    // ---------- Browsing ----------

    partial void OnSearchTextChanged(string value)
    {
        _temporaryPackChoice.Clear(); // a new search shows its matches in every pack
        // Clearing the search (often done by the app itself before it shows something) updates the list at once.
        if (string.IsNullOrWhiteSpace(value)) ApplyFilter();
        else _ = SearchSoon();
    }
    partial void OnSelectedKindChanged(string value) => ApplyFilter();
    partial void OnShowTilesChanged(bool value)
    {
        ApplyFilter();
        OnPropertyChanged(nameof(ListItems));
        OnPropertyChanged(nameof(TileItems));
    }
    // Only the view on show gets the items. The tiles don't scroll virtually (every tile is made), so a hidden tile view
    // bound to the list made up to 20,000 tiles on each search and asked for their thumbnails.
    public IEnumerable<object>? ListItems => ShowTiles ? null : Rows;
    public IEnumerable<AssetItem>? TileItems => ShowTiles ? Assets : null;
    partial void OnSourceModeChanged(bool value)
    {
        RefreshPacks(filter: false); // the Source page also lists packs that only have parked .blend files
        ApplyFilter();
    }
    partial void OnPackFilterChanged(string value)
    {
        // Typing in the pack box only narrows the pack menu: the file list changes only if the picked pack does.
        var before = (SelectedPack?.Info?.Key, SelectedPack?.View);
        RefreshPacks(filter: false);
        if ((SelectedPack?.Info?.Key, SelectedPack?.View) != before) ApplyFilter();
    }
    partial void OnSelectedPackChanged(PackItem? value)
    {
        // Picking a pack in the menu ends "several packs open" (the menu is one pack or all).
        if (!_refreshingPacks && _openPacks != null) { _openPacks = null; OpenPacksText = ""; OnOpenPacksChanged(); }
        OnPropertyChanged(nameof(PackButtonLabel));
        LoadPackEditor(value is { Parked: false } ? value.Info : null);
        if (!_refreshingPacks) ApplyFilter();
    }

    private bool _refreshingPacks;

    /// <param name="filter">False when the caller rebuilds the list itself straight after (it used to be built twice).</param>
    private void RefreshPacks(bool filter = true)
    {
        _refreshingPacks = true;
        try { RefreshPackList(); }
        finally { _refreshingPacks = false; }
        if (filter) ApplyFilter();
    }

    private void RefreshPackList()
    {
        var keep = SelectedPack?.Info?.Key;
        var keepView = SelectedPack?.View;
        Packs.Clear();
        // Each page only offers packs it has files for: a pack that is only a .blend isn't in the Library's list, and a pack
        // with no source files isn't in the Source page's.
        var all = _views.Where(v => v.Catalogue != null).SelectMany(v => v.Catalogue!.Packs
            .Where(p => !PackDetector.InQuarantine(p.Key) && (SourceMode ? v.PacksWithSource : v.PacksWithLibraryFiles).Contains(p.Key))
            .Select(p => (v, p, Parked: false))).ToList();
        if (all.Count == 0 && _views.All(v => v.Catalogue == null)) return;
        if (SourceMode)
            foreach (var v in _views.Where(v => v.Catalogue != null))
                all.AddRange(SourceFiles.ParkedOnlyPacks(v.BlendSources, v.Catalogue!.Packs).Select(p => (v, p, Parked: true)));
        Packs.Add(new PackItem(null, $"All packs ({all.Count})"));
        foreach (var (v, p, parked) in all.OrderBy(x => x.p.Name, NaturalOrder.Instance).ThenBy(x => x.p.Vendor, NaturalOrder.Instance))
        {
            if (PackFilter.Length > 0 && !(p.Name + " " + p.Vendor + " " + p.Key).Contains(PackFilter, StringComparison.OrdinalIgnoreCase)) continue;
            Packs.Add(new PackItem(p, p.Name, v, parked));
        }
        SelectedPack = Packs.FirstOrDefault(p => p.Info?.Key == keep && p.View == keepView) ?? Packs.FirstOrDefault();
    }

    // ---------- Sort and packages that open ----------
    public IReadOnlyList<string> SortChoices => ListSorting.FileChoices;
    [ObservableProperty] private string _sortBy = ListSorting.FileChoices[0];
    partial void OnSortByChanged(string value) => ApplyFilter();
    /// <summary>Packages the user opened (true) or closed (false), by library and path. Kept while the app runs.</summary>
    private readonly Dictionary<string, bool> _packageChoice = new(StringComparer.OrdinalIgnoreCase);
    private static string PackageKey(LibraryView? v, string path) => (v?.Paths.Root ?? "") + "|" + path;

    /// <summary>Opens or closes a package row in the list, in place (the selection and preview stay).</summary>
    [RelayCommand]
    public void ToggleOpen(AssetItem? row)
    {
        if (row is not { CanOpen: true }) return;
        var at = Rows.IndexOf(row);
        if (at < 0) return;
        var open = !row.IsOpen;
        _packageChoice[OpenKey(row)] = open;
        row.IsOpen = open;
        if (open)
        {
            InsertRows(at + 1, RowsUnder(row)); // one change for all of them
        }
        else
        {
            int n = 0;
            while (at + 1 + n < Rows.Count && Rows[at + 1 + n] is AssetItem under && under.Depth > row.Depth) n++;
            RemoveRows(at + 1, n);
        }
    }

    /// <summary>Which open/closed choice and sort a row remembers: packages by path, models by id (both per library).</summary>
    private static string OpenKey(AssetItem row) => row.IsPackage ? PackageKey(row.View, row.Record.Path) : PackageKey(row.View, "#" + row.Record.Id);

    /// <summary>Package rows sorted their own way (right-click > Sort what's inside), by <see cref="OpenKey"/>.</summary>
    private readonly Dictionary<string, FileSort> _packageSort = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The sort a package's files are shown in: its own if one was picked, else the list's.</summary>
    public FileSort SortInside(AssetItem pkg) => _packageSort.TryGetValue(OpenKey(pkg), out var s) ? s : ListSorting.Parse(SortBy);

    /// <summary>Right-click > Sort what's inside: sorts just this package's files (null goes back to the list's sort).</summary>
    public void SetSortInside(AssetItem pkg, FileSort? sort)
    {
        if (sort is { } s) _packageSort[OpenKey(pkg)] = s; else _packageSort.Remove(OpenKey(pkg));
        if (!pkg.IsOpen) { ToggleOpen(pkg); return; }
        ToggleOpen(pkg); ToggleOpen(pkg); // close and open again, in the new order
    }

    /// <summary>
    /// The rows shown under an opened row: a package's files, or a model's textures and materials. A model inside an
    /// opened package that was opened before opens again.
    /// </summary>
    private List<AssetItem> RowsUnder(AssetItem row) => RowsUnder(row, _packageChoice, _packageSort);

    /// <summary>Like <see cref="RowsUnder(AssetItem)"/>, with the open/closed choices and package sorts passed in (copies of
    /// them when the background search builds the list).</summary>
    private static List<AssetItem> RowsUnder(AssetItem row, IReadOnlyDictionary<string, bool> choices, IReadOnlyDictionary<string, FileSort> sorts)
    {
        var rows = new List<AssetItem>();
        var packs = row.View?.Catalogue?.PackIndex();
        IEnumerable<AssetRecord> kids;
        if (row.IsPackage)
            kids = sorts.TryGetValue(OpenKey(row), out var sort) ? ListSorting.Sort(row.Kids!, sort, a => packs?.GetValueOrDefault(a.PackKey)?.Name ?? a.PackKey) : row.Kids!;
        else
            kids = ListSorting.Sort(row.RelatedIds.Select(id => row.View?.ById(id)).OfType<AssetRecord>().Where(r => !PackDetector.InQuarantine(r.Path)), FileSort.NameAToZ);
        foreach (var k in kids)
        {
            var item = new AssetItem(k, packs?.GetValueOrDefault(k.PackKey), row.View) { Depth = row.Depth + 1, UnderPack = row.UnderPack };
            rows.Add(item);
            // Textures under a model don't open again (a model's textures are the end of the line).
            if (row.IsPackage && item.CanOpen && choices.TryGetValue(OpenKey(item), out var open) && open)
            {
                item.IsOpen = true;
                rows.AddRange(RowsUnder(item, choices, sorts));
            }
        }
        return rows;
    }

    /// <summary>The rows under a pack heading: its files, with any package or model in it that was opened before opened again.</summary>
    private static List<AssetItem> ItemsOf(PackRow pack, IReadOnlyDictionary<string, bool> choices, IReadOnlyDictionary<string, FileSort> sorts) =>
        ItemsFor(pack.Group.Files, _ => pack.Info, _ => pack.View, underPack: true, choices, sorts);

    private static List<AssetItem> ItemsFor(IEnumerable<PackageRow> rows, Func<AssetRecord, PackInfo?> packOf, Func<AssetRecord, LibraryView?> viewOf,
        bool underPack, IReadOnlyDictionary<string, bool> choices, IReadOnlyDictionary<string, FileSort> sorts)
    {
        var items = new List<AssetItem>();
        foreach (var r in rows)
        {
            if (items.Count >= MaxListed) break;
            var item = new AssetItem(r.Record, packOf(r.Record), viewOf(r.Record)) { Kids = r.Record.IsInContainer ? null : r.Kids, UnderPack = underPack };
            items.Add(item);
            if (!item.CanOpen) continue;
            // A package opened by the user or by a search, or a model whose textures were opened.
            if (!(choices.TryGetValue(OpenKey(item), out var chosen) ? chosen : item.IsPackage && r.Open)) continue;
            item.IsOpen = true;
            items.AddRange(RowsUnder(item, choices, sorts));
        }
        return items;
    }

    /// <summary>Tiles view: double-clicking a package shows it opened in the list view.</summary>
    public void OpenInList(AssetItem pkg)
    {
        _packageChoice[PackageKey(pkg.View, pkg.Record.Path)] = true;
        ShowTiles = false;
        Ui?.SelectAssets(new HashSet<string> { pkg.Record.Id }, revealMissing: false);
    }

    // ---------- Filtering the list ----------
    // Typing searches after a short pause and in the background, so keys never wait for the list. Everything else
    // (picking a kind, a pack, a sort...) updates at once, because the app sometimes acts on the new list straight after.

    /// <summary>How long typing has to pause before the search runs (a fast typist presses a key every 100 to 150 ms).</summary>
    public const int SearchDelayMs = 200;
    /// <summary>"Searching..." only shows when a search takes at least this long, so quick searches don't flicker.</summary>
    public const int SearchingNoteDelayMs = 300;
    private int _filterVersion;
    private CancellationTokenSource? _searchCts;
    /// <summary>Background work still running (a search or a library being opened). Used by the headless benchmark.</summary>
    private int _pendingWork;
    public bool IsWorking => _pendingWork > 0;
    [ObservableProperty] private bool _isSearching;

    private async Task SearchSoon()
    {
        var version = ++_filterVersion;
        _searchCts?.Cancel();
        var cts = _searchCts = new CancellationTokenSource();
        _pendingWork++;
        try
        {
            await Task.Delay(SearchDelayMs);
            if (version != _filterVersion) return;
            var input = CaptureFilter();
            var work = Task.Run(() => ComputeFilter(input, cts.Token), cts.Token);
            if (await Task.WhenAny(work, Task.Delay(SearchingNoteDelayMs)) != work && version == _filterVersion) IsSearching = true;
            FilterResult result;
            try { result = await work; }
            catch (OperationCanceledException) { return; }
            catch (Exception) when (version == _filterVersion)
            {
                // Most likely the catalogue changed under the search (a scan or import finished): search again, here.
                ApplyFilter();
                return;
            }
            if (version == _filterVersion) ShowFilterResult(result);
        }
        finally
        {
            _pendingWork--;
            if (version == _filterVersion) IsSearching = false;
            cts.Dispose();
            if (ReferenceEquals(_searchCts, cts)) _searchCts = null;
        }
    }

    /// <summary>Rebuilds the list now, on this thread. A search still waiting or running is dropped (this one is newer).</summary>
    private void ApplyFilter()
    {
        ++_filterVersion;
        _searchCts?.Cancel();
        IsSearching = false;
        ShowFilterResult(ComputeFilter(CaptureFilter(), CancellationToken.None));
    }

    private sealed record FilterView(LibraryView View, AssetRecord[] Assets, AssetRecord[] BlendSources, Dictionary<string, PackInfo> Packs);
    private sealed record FilterInput(List<FilterView> Views, string[] Words, bool KindSet, AssetKind Kind, bool Tiles,
        bool SourceMode, PackInfo? Pack, LibraryView? PackView, FileSort Sort, Dictionary<string, bool> Choices, Dictionary<string, FileSort> Sorts,
        Dictionary<string, bool> PackChoices, HashSet<string>? Packs = null);
    private sealed record FilterResult(IReadOnlyList<object> Rows, string Count);

    /// <summary>Everything the list depends on, copied, so the search can run in the background while the app carries on.</summary>
    private FilterInput CaptureFilter()
    {
        bool kindSet = SelectedKind != "All kinds" && Enum.TryParse<AssetKind>(SelectedKind, out _);
        return new FilterInput(
            _views.Where(v => v.Catalogue != null).Select(v => new FilterView(v, v.Catalogue!.Assets.ToArray(), v.BlendSources.ToArray(), v.Catalogue.PackIndex())).ToList(),
            string.IsNullOrWhiteSpace(SearchText) ? Array.Empty<string>() : SearchText.Split(' ', StringSplitOptions.RemoveEmptyEntries),
            kindSet, kindSet ? Enum.Parse<AssetKind>(SelectedKind) : AssetKind.Other,
            ShowTiles, SourceMode, SelectedPack?.Info, SelectedPack?.View, ListSorting.Parse(SortBy),
            new Dictionary<string, bool>(_packageChoice, StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, FileSort>(_packageSort, StringComparer.OrdinalIgnoreCase),
            PackChoices(),
            _openPacks == null ? null : new HashSet<string>(_openPacks, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Works out the rows of the list. Touches nothing on screen, so it can run in the background.</summary>
    private static FilterResult ComputeFilter(FilterInput f, CancellationToken ct)
    {
        if (f.Views.Count == 0) return new FilterResult(Array.Empty<object>(), "");
        var words = f.Words;
        var all = new List<AssetRecord>();
        // Which library each listed file is in. With one library open (the usual case) that's always the same one, so the
        // big lookup is only kept when several libraries are shown together.
        var single = f.Views.Count == 1 ? f.Views[0] : null;
        var viewOf = new Dictionary<AssetRecord, FilterView>(ReferenceEqualityComparer.Instance);
        var packagesAt = new Dictionary<string, AssetRecord>(StringComparer.OrdinalIgnoreCase);
        int sources = 0;
        foreach (var fv in f.Views)
        {
            ct.ThrowIfCancellationRequested();
            var v = fv.View;
            if (f.Packs == null && f.PackView is { } pv && pv != v) continue;
            var root = v.Paths.Root + "|";
            // One pass over the files, no intermediate lists: it runs over every file of the library on each search.
            void Consider(AssetRecord a)
            {
                if (f.Packs != null) { if (!f.Packs.Contains(root + a.PackKey)) return; }
                else if (f.Pack is { } pi && !a.PackKey.Equals(pi.Key, StringComparison.OrdinalIgnoreCase)) return;
                if (!a.IsInContainer && a.Kind is AssetKind.UnityPackage or AssetKind.Archive) { packagesAt.TryAdd(PackageKey(v, a.Path), a); if (single == null) viewOf[a] = fv; }
                // Tiles show packages as one tile each; the list opens them.
                if (f.Tiles && a.IsInContainer) return;
                if (f.KindSet && a.Kind != f.Kind) return;
                // Name, path and tags: matching the pack name too would return every file in a pack. Tags match broad or specific ("vehicle", "car").
                foreach (var w in words)
                    if (!(a.Name.Contains(w, StringComparison.OrdinalIgnoreCase)
                          || (a.InnerPath ?? a.Path).Contains(w, StringComparison.OrdinalIgnoreCase)
                          || a.Tags.Any(t => Tags.Matches(t, w)))) return;
                all.Add(a);
                if (single == null) viewOf[a] = fv;
            }
            foreach (var a in fv.Assets)
            {
                // Files in _ToDelete are on their way out: the Delete list page deals with them, browsing doesn't show them.
                if (PackDetector.InQuarantine(a.Path)) continue;
                // Source files (.blend, .psd, _Source folders...) have their own page; the Library lists the rest.
                if (v.IsSource(a) != f.SourceMode) { if (!f.SourceMode) sources++; continue; }
                Consider(a);
            }
            if (f.SourceMode) foreach (var a in fv.BlendSources) Consider(a);
        }
        ct.ThrowIfCancellationRequested();
        FilterView? FilterViewOf(AssetRecord a) => single ?? viewOf.GetValueOrDefault(a);
        PackInfo? PackOf(AssetRecord a) => FilterViewOf(a)?.Packs.GetValueOrDefault(a.PackKey);
        string PackName(AssetRecord a) => PackOf(a)?.Name ?? a.PackKey;
        LibraryView? ViewOf(AssetRecord a) => FilterViewOf(a)?.View;
        // Every file inside a package has the same key: make each key once, not once per file.
        var keys = new Dictionary<(LibraryView?, string), string>();
        string KeyOf(AssetRecord a)
        {
            var k = (ViewOf(a), a.Path);
            if (!keys.TryGetValue(k, out var key)) keys[k] = key = PackageKey(k.Item1, a.Path);
            return key;
        }
        int cap = f.Tiles ? MaxTiles : MaxListed;
        int total, insideCount = 0;
        var items = new List<object>();
        string where = "", note = "";
        if (f.Tiles)
        {
            total = all.Count;
            foreach (var a in ListSorting.Sort(all, f.Sort, PackName).Take(cap)) items.Add(new AssetItem(a, PackOf(a), ViewOf(a)));
        }
        else
        {
            var filtering = words.Length > 0 || f.KindSet;
            // Keys include the library, so same-named packages in two libraries stay apart.
            var rows = PackageTree.Build(all, f.Sort, PackName, k => packagesAt.GetValueOrDefault(k),
                k => f.Choices.TryGetValue(k, out var c) ? c : null,
                filtering, KeyOf);
            ct.ThrowIfCancellationRequested();
            total = rows.Count(r => r.Depth == 0);
            insideCount = all.Count(a => a.IsInContainer);
            if (f.Pack != null)
            {
                // One pack picked: just its files, a heading would only repeat its name.
                items.AddRange(ItemsFor(rows.Where(r => r.Depth == 0), PackOf, ViewOf, underPack: false, f.Choices, f.Sorts));
            }
            else
            {
                var groups = PackGroups.Build(rows, f.Sort, a => PackageKey(ViewOf(a), a.PackKey), PackName,
                    k => f.PackChoices.TryGetValue(k, out var c) ? c : null, cap);
                foreach (var g in groups)
                {
                    ct.ThrowIfCancellationRequested();
                    var row = new PackRow(g, PackOf(g.Files[0].Record), ViewOf(g.Files[0].Record));
                    items.Add(row);
                    if (g.Open) items.AddRange(ItemsOf(row, f.Choices, f.Sorts));
                }
                if (groups.Count > 0) where = groups.Count == 1 ? " in 1 pack" : $" in {groups.Count:N0} packs";
                if (groups.Any(g => g.HeldBack)) note = " · long list, so some packs start closed (▸ opens one)";
            }
        }
        var cut = total > cap && (f.Tiles || f.Pack != null);
        var count = (cut ? $"{total:N0} matches, showing the first {cap:N0} (narrow the search)" : $"{total:N0} items{where}") +
                    (insideCount > 0 ? $" · {insideCount:N0} inside packages (▸ opens one)" : "") + note +
                    (!f.SourceMode && sources > 0 ? $" · {sources:N0} source files are on the Source page" : "");
        return new FilterResult(items, count);
    }

    private void ShowFilterResult(FilterResult r)
    {
        ReplaceRows(r.Rows); // one change for the whole list, not one per row
        ResultCount = r.Count;
        // The preview follows the list: a file that is no longer listed (another pack picked) isn't left showing.
        if (Current is { } cur && !Assets.Any(x => x.View == cur.View && x.Record.Id.Equals(cur.Record.Id, StringComparison.OrdinalIgnoreCase)))
        {
            Selection.Clear();
            SelectionText = "";
            Current = null;
        }
    }

    public void OnSelectionChanged(IEnumerable<AssetItem> selected)
    {
        Selection.Clear();
        Selection.AddRange(selected);
        SelectionText = Selection.Count switch
        {
            0 => "",
            1 => "1 selected",
            _ => $"{Selection.Count} selected ({CatalogueExporter.Bytes(Selection.Sum(s => s.Record.Size))})",
        };
        var last = Selection.LastOrDefault();
        if (last != Current) Current = last;
    }

    partial void OnCurrentChanged(AssetItem? value) => _ = ShowPreview(value);

    /// <summary>Set while a .unitypackage, zip, rar or 7z is selected in the Library: its contents and previews.</summary>
    [ObservableProperty] private PackageContentsViewModel? _packageContents;

    private async Task ShowPreview(AssetItem? item)
    {
        _audio.Stop();
        IsPlaying = false;
        PreviewImage = null; PreviewText = null; IsModelPreview = false; IsAudioPreview = false; Viewer.Clear(); PackageContents?.StopSound(); PackageContents = null;
        ClearColoursAndShapes();
        IsBlendSelected = item != null && !item.Record.IsInContainer && item.Record.Extension == ".blend";
        Related.Clear(); RelatedNotes = "";
        EditTags = item == null ? "" : string.Join(", ", item.Record.Tags);
        SuggestedTags = item == null ? "" : string.Join(", ", TagSuggester.Suggest(item.Record, item.Pack?.Name).Where(t => !item.Record.Tags.Contains(t)));
        ShowSmartTagsOf(item);
        var view = item?.View;
        if (item == null || view == null) { Details = ""; return; }
        var paths = view.Paths;

        var a = item.Record;
        Details = DescribeAsset(item);
        if (view.Relations != null && view.Catalogue != null)
        {
            var packs = view.Catalogue.PackIndex();
            var byId = view.Catalogue.Assets.ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Add(AssetRecord r) { if (!PackDetector.InQuarantine(r.Path) && seen.Add(r.Id)) Related.Add(new AssetItem(r, packs.GetValueOrDefault(r.PackKey), view)); }
            if (item.Group is { } g)
            {
                foreach (var id in g.RelatedIds.Concat(g.Variants?.SelectMany(x => x.TextureIds) ?? Enumerable.Empty<string>()))
                    if (byId.TryGetValue(id, out var r)) Add(r);
            }
            var rel = view.Relations.Find(a);
            foreach (var r in rel.Required) Add(r);
            int groupCount = Related.Count;
            foreach (var r in rel.Suggested.Take(60)) Add(r);
            RelatedNotes = (item.Group != null ? $"{groupCount} file(s) go with it when you send it to a project. " : $"{rel.Required.Count} needed. ") +
                           (rel.Suggested.Count > 0 ? $"{rel.Suggested.Count} suggested. " : "") + string.Join(" ", rel.Notes);
        }

        var ext = a.Extension;
        if (a.Kind is AssetKind.UnityPackage or AssetKind.Archive && !a.IsInContainer)
        {
            // What's inside, with previews. The package is only read.
            var pkg = paths.Full(a.Path);
            var pc = new PackageContentsViewModel(() => Task.FromResult<string?>(File.Exists(pkg) ? pkg : null),
                Path.Combine(paths.TempDir, "package-preview", Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(pkg + "|" + a.Size)))[..16]));
            PackageContents = pc;
            await pc.LoadAsync();
            return;
        }
        if (ext == ".blend")
        {
            // One inside a zip or package is copied out to the app's scratch folder first.
            var blendFile = a.IsInContainer ? await Task.Run(() => ContainerAccess.LocalFile(a, paths)) : paths.Full(a.Path);
            if (item != Current) return;
            if (blendFile == null) { Details += "\nCouldn't get the .blend out of its package for a preview."; return; }
            await ShowBlendPreview(item, blendFile, paths);
            return;
        }
        bool image = Classifier.IsPreviewableImage(ext), model = Classifier.IsPreviewableModel(ext), audio = a.Kind == AssetKind.Audio, text = Classifier.IsText(ext) || ext is ".xlsx";
        if (!(image || model || audio || text)) return;

        try
        {
            if (a.IsInContainer) Status = "Pulling the file out of its package for preview...";
            var file = await Task.Run(() => ContainerAccess.LocalFile(a, paths));
            if (file == null || item != Current) return;

            if (image)
                PreviewImage = await Task.Run(() => BitmapHelper.Load(file));
            else if (model)
            {
                var m = await Task.Run(() => ModelPreview.Load(file));
                var options = await Task.Run(() => AttachTextures(m, a, view));
                if (item != Current) return;
                Viewer.Show(m, options.Select(o => new TextureOption(o.Name, () =>
                {
                    var f = ContainerAccess.LocalFile(o.Texture, view.Paths);
                    return f == null ? null : BitmapHelper.LoadPixels(f);
                })));
                IsModelPreview = true;
                SetupColoursAndShapes(item.Group);
                if (item.Group?.Colours is { Count: > 1 } cs) Details += $"\n🎨 {cs.Count} colours from one texture sheet (one mesh; in Unity one material per colour)";
                if (item.Group?.Shapes is { Count: > 0 } shs) Details += $"\nShapes: Main, {string.Join(", ", shs.Select(x => x.Name))}";
                Details += $"\nMesh: {m.Triangles:N0} triangles, {m.Vertices:N0} vertices, {m.Meshes.Count} meshes, {m.Materials} materials" +
                           (m.Bones > 0 ? $", rigged ({m.Bones} bone links)" : "") + (m.Animations > 0 ? $", {m.Animations} animation clip(s)" : "") +
                           (m.TextureNames.Count > 0 ? "\nTextures it asks for: " + string.Join(", ", m.TextureNames.Distinct()) : "") +
                           (m.Meshes.Any(x => x.TextureFile != null) ? "\nPreview uses: " + string.Join(", ", m.Meshes.Select(x => x.TextureFile).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)) : "");
                if (BlendColours.IsPlainGrey(m) && view.Catalogue is { } cat && BlendColours.BlendFor(a, cat.Assets) is { } blend)
                    await ShowBlendColours(item, m, blend, view);
            }
            else if (audio)
            {
                IsAudioPreview = true;
                var (peaks, facts) = await Task.Run(() => AudioPlayer.Describe(file, 600));
                if (item != Current) return;
                if (peaks != null) PreviewImage = BitmapHelper.ToBitmap(Waveform.Render(peaks, 600, 160));
                Details += facts != null ? "\nSound: " + facts : "\nThe app can't read this kind of sound file, so there's no waveform.";
                if (!_audio.IsSupported) Details += "\n(Sound playback works on Windows.)";
            }
            else if (text)
                PreviewText = await Task.Run(() => ext == ".xlsx" ? XlsxText.Read(file) : ReadHead(file));
            if (a.IsInContainer) Status = "Ready.";
        }
        catch (Exception ex)
        {
            Details += "\nPreview failed: " + ex.Message;
        }
    }

    /// <summary>
    /// A .blend on the Source page: Blender exports the whole scene as one model in the app's scratch folder (the .blend
    /// is only read, never saved), so you see every model in the file together. Reused until the file changes.
    /// </summary>
    private async Task ShowBlendPreview(AssetItem item, string full, LibraryPaths paths)
    {
        var view = item.View;
        var blender = AssetLibrarian.Core.Blender.BlendSplitter.FindBlender(Settings.BlenderPath);
        if (blender == null) { Details += "\nInstall Blender (free, blender.org) to preview .blend files, or set its path in ⚙ Settings."; return; }
        var fi = new FileInfo(full);
        if (!fi.Exists) { Details += "\nThe file isn't there any more (scan again)."; return; }
        try
        {
            Status = $"Asking Blender for a preview of {fi.Name} (a few seconds the first time)...";
            if (await BlendModel(item, blender, full, paths) is not { } m) return;
            if (view != null) await Task.Run(() => AttachBlendTextures(m, item.Record, view));
            if (item != Current) return;
            Viewer.Show(m, Array.Empty<TextureOption>());
            IsModelPreview = true;
            Details += $"\nPreview: everything in the .blend together ({m.Meshes.Count} meshes, {m.Triangles:N0} triangles). Blender only reads the file.";
            Status = "Ready.";
        }
        catch (Exception ex)
        {
            if (item == Current) Details += "\nPreview failed: " + ex.Message;
            Status = "Ready.";
        }
    }

    private readonly SemaphoreSlim _blendGate = new(1);

    /// <summary>
    /// The whole .blend as one model, through Blender, one at a time. Null when another file was picked while waiting, so
    /// clicking down a list doesn't start Blender for each file. Reused until the .blend changes.
    /// </summary>
    private async Task<PreviewModel?> BlendModel(AssetItem item, string blender, string full, LibraryPaths paths)
    {
        await _blendGate.WaitAsync();
        try
        {
            if (item != Current) return null;
            var fi = new FileInfo(full);
            var key = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes($"{full}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}|colours2")))[..16];
            var fbx = await AssetLibrarian.Core.Blender.BlendSplitter.PreviewAsync(blender, full, Path.Combine(paths.TempDir, "blend-preview", key));
            return await Task.Run(() =>
            {
                var m = ModelPreview.Load(fbx);
                m.Folder = Path.GetDirectoryName(fbx);
                return m;
            });
        }
        finally { _blendGate.Release(); }
    }

    /// <summary>Textures of a model Blender made: the copy Blender put beside it, else the pack's texture of that name.</summary>
    private static void AttachBlendTextures(PreviewModel m, AssetRecord a, LibraryView view)
    {
        var cache = new Dictionary<string, Pixels?>(StringComparer.OrdinalIgnoreCase);
        foreach (var mesh in m.Meshes)
        {
            if (string.IsNullOrEmpty(mesh.TextureName)) continue;
            if (!cache.TryGetValue(mesh.TextureName, out var px))
            {
                try
                {
                    var file = m.Folder == null ? null : Directory.EnumerateFiles(m.Folder, "*", SearchOption.AllDirectories)
                        .FirstOrDefault(f => Path.GetFileName(f).Equals(mesh.TextureName, StringComparison.OrdinalIgnoreCase)); // Blender may use a "preview.fbm" folder
                    if (file == null)
                        file = view.Catalogue?.Assets.FirstOrDefault(t => t.Kind == AssetKind.Texture && !t.IsInContainer && !PackDetector.InQuarantine(t.Path)
                            && t.PackKey.Equals(a.PackKey, StringComparison.OrdinalIgnoreCase) && t.Name.Equals(mesh.TextureName, StringComparison.OrdinalIgnoreCase)) is { } t
                            ? view.Paths.Full(t.Path) : null;
                    if (file != null) px = BitmapHelper.LoadPixels(file);
                }
                catch (Exception) { px = null; }
                cache[mesh.TextureName] = px;
            }
            mesh.Texture = px;
            if (px != null) mesh.TextureFile = mesh.TextureName;
        }
    }

    /// <summary>
    /// A model saved as plain grey whose pack has a .blend of the same name (older Blender exports lost their colours that
    /// way): shows the .blend's version once Blender has made it. The grey one stays when that doesn't work.
    /// </summary>
    private async Task ShowBlendColours(AssetItem item, PreviewModel grey, AssetRecord blend, LibraryView view)
    {
        var about = $"\nThis file is saved as plain grey. Its colours are in {blend.Name}";
        var full = view.Paths.Full(blend.Path);
        if (!File.Exists(full)) return;
        var blender = AssetLibrarian.Core.Blender.BlendSplitter.FindBlender(Settings.BlenderPath);
        if (blender == null) { Details += about + ": install Blender (free, blender.org) to preview them, or set its path in ⚙ Settings."; return; }
        var working = $"Getting the colours from {blend.Name} with Blender (a few seconds the first time)...";
        try
        {
            Status = working;
            if (await BlendModel(item, blender, full, view.Paths) is not { } m) return;
            await Task.Run(() => AttachBlendTextures(m, item.Record, view));
            if (item != Current || Viewer.Model != grey || m.Meshes.Count == 0 || BlendColours.IsPlainGrey(m)) return;
            Viewer.Show(m);
            _mainModel = m;
            Details += about + ", so the preview shows that one. The file itself is still grey when you send it to a project.";
            var a = item.Record;
            item.Thumbnail = await Task.Run(() =>
            {
                var bmp = BitmapHelper.ToBitmap(ModelPreview.Render(m, 128, 128, background: 0xFF22262C));
                Directory.CreateDirectory(view.Paths.ThumbsDir);
                bmp.Save(ThumbnailFile(a, view.Paths, true));
                return bmp;
            });
        }
        catch (Exception ex)
        {
            if (item != Current) return;
            Details += about + ", but Blender couldn't open it: " + ex.Message;
        }
        finally { if (Status == working) Status = "Ready."; }
    }

    // "|2": model pictures made before their colours were fixed are drawn again. Raise it when model drawing changes.
    private static string ThumbnailFile(AssetRecord a, LibraryPaths paths, bool model) =>
        Path.Combine(paths.ThumbsDir, Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(
            System.Text.Encoding.UTF8.GetBytes($"{a.Id}|{a.Size}|{a.Modified.Ticks}{(model ? "|2" : "")}")))[..20] + ".png");

    private static string ReadHead(string file)
    {
        using var sr = new StreamReader(file);
        var buf = new char[20000];
        int n = sr.Read(buf, 0, buf.Length);
        return new string(buf, 0, n) + (sr.EndOfStream ? "" : "\n...");
    }

    /// <summary>Puts textures on the model's meshes and returns the colour textures you can swap between.</summary>
    private static List<(string Name, AssetRecord Texture)> AttachTextures(PreviewModel m, AssetRecord a, LibraryView view)
    {
        var options = new List<(string Name, AssetRecord Texture)>();
        if (view.Relations == null || view.Catalogue == null) return options;
        var paths = view.Paths;
        var rel = view.Relations.Find(a);
        var textures = rel.Required.Concat(rel.Suggested).Where(r => r.Kind == AssetKind.Texture).ToList();
        var byId = view.Catalogue.Assets.ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
        var known = view.Groups?.GroupFor(a.Id)?.MapKinds;
        // A map found by how it looks at import (generic file name) is never used as the colour texture.
        bool IsColour(AssetRecord t) => known?.ContainsKey(t.Id) != true && TextureGuess.LooksLikeColour(t.Name);
        // A saved group knows its textures for sure: use those first (the first variant when there are choices).
        if (view.Groups?.GroupFor(a.Id) is { } g)
        {
            var groupTex = g.RelatedIds.Concat(g.Variants?.FirstOrDefault()?.TextureIds ?? new()).Select(id => byId.GetValueOrDefault(id))
                .Where(r => r is { Kind: AssetKind.Texture }).Select(r => r!).ToList();
            textures = groupTex.Concat(textures.Where(t => !groupTex.Contains(t))).ToList();
            foreach (var v in g.Variants ?? new())
                if (v.TextureIds.Select(id => byId.GetValueOrDefault(id)).FirstOrDefault(r => r != null && IsColour(r)) is { } vt)
                    options.Add((v.Name, vt));
        }
        var cache = new Dictionary<string, Pixels?>();
        Pixels? Get(AssetRecord t)
        {
            if (cache.TryGetValue(t.Id, out var px)) return px;
            try { var f = ContainerAccess.LocalFile(t, paths); px = f == null ? null : BitmapHelper.LoadPixels(f); }
            catch (Exception) { px = null; }
            return cache[t.Id] = px;
        }
        // A Synty MaterialList says for sure which colour texture the model uses (the FBX may name an effect map).
        // That texture can live in another pack (e.g. POLYGON Generic), so look in the whole library if it's not nearby.
        // Each mesh can use a different texture, so the list is asked per mesh.
        var listed = ListedTextures(a, view, textures, m.Meshes);
        // Otherwise the texture the material names; otherwise the first colour texture.
        var fallback = listed.Values.FirstOrDefault(t => t != null) ?? textures.FirstOrDefault(IsColour);
        var used = new List<AssetRecord>();
        foreach (var mesh in m.Meshes)
        {
            var named = mesh.TextureName == null ? null : textures.FirstOrDefault(t => t.Name.Equals(mesh.TextureName, StringComparison.OrdinalIgnoreCase));
            var pick = listed.GetValueOrDefault(mesh) ?? (named != null && IsColour(named) ? named : mesh.HasOwnColour ? null : fallback); // its own colour beats a guess
            if (pick == null) continue;
            mesh.Texture = Get(pick);
            if (mesh.Texture == null) continue;
            mesh.TextureFile = pick.Name;
            if (!used.Contains(pick)) used.Add(pick);
        }

        // A model shown in its own material colours gets no texture picker: a colour palette on it only looks wrong.
        if (TextureVariants.PlainColourOnly(m)) return options; // only variants someone saved on purpose

        bool Usable(AssetRecord t) => t.Kind == AssetKind.Texture && IsColour(t) && Classifier.IsPreviewableImage(t.Extension)
                                      && !PackDetector.InQuarantine(t.Path) && !AssetLibrarian.Core.Import.PackIcon.IsPicture(t.Name);
        if (used.Count > 0)
        {
            // Only real variations of the textures it uses (Texture_01_A, _01_B, _02_A...), looked for next to each of them:
            // not every colour texture of the pack (decals, other atlases).
            var pool = textures.Where(Usable).ToList();
            foreach (var u in used)
                pool.AddRange(view.Catalogue.Assets.Where(t => Usable(t) && t.PackKey == u.PackKey
                                                                && (u.IsInContainer ? t.IsInContainer && t.Path == u.Path : !t.IsInContainer)));
            var names = used.Select(u => u.Name).ToList();
            foreach (var t in TextureVariants.Of(names, pool.DistinctBy(t => t.Id), t => t.Name))
                if (!options.Any(o => o.Texture.Id == t.Id)) options.Add((t.Name, t));
            return options;
        }

        // No texture found for it: offer the colour textures it may use to try, the related ones and then the pack's,
        // the model's folder first.
        foreach (var t in textures.Where(t => IsColour(t) && Classifier.IsPreviewableImage(t.Extension)))
            if (!options.Any(o => o.Texture.Id == t.Id)) options.Add((t.Name, t));
        if (a.PackKey.Length > 0)
        {
            var folder = Path.GetDirectoryName(a.InnerPath ?? a.Path)?.Replace('\\', '/') ?? "";
            foreach (var t in view.Catalogue.Assets
                         .Where(t => t.PackKey == a.PackKey && Usable(t))
                         .OrderBy(t => (Path.GetDirectoryName(t.InnerPath ?? t.Path)?.Replace('\\', '/') ?? "") == folder ? 0 : 1)
                         .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase).Take(40))
                if (!options.Any(o => o.Texture.Id == t.Id)) options.Add((t.Name, t));
        }
        return options;
    }

    /// <summary>
    /// For each mesh, the colour texture a Synty "MaterialList_*.txt" in the model's pack names for it (by mesh name,
    /// else by the model's name): found among the model's related textures, then in its pack, then anywhere in the
    /// library. Meshes the list doesn't name are left out.
    /// </summary>
    private static Dictionary<PreviewMesh, AssetRecord?> ListedTextures(AssetRecord a, LibraryView view, List<AssetRecord> nearby, List<PreviewMesh> meshes)
    {
        var result = new Dictionary<PreviewMesh, AssetRecord?>();
        var cat = view.Catalogue!;
        var lists = cat.Assets.Where(x => !x.IsInContainer && MaterialList.IsMaterialList(x.Name)
                                          && (x.PackKey == a.PackKey && a.PackKey.Length > 0
                                              || a.Path.StartsWith((Path.GetDirectoryName(x.Path)?.Replace('\\', '/') ?? "\0") + "/", StringComparison.OrdinalIgnoreCase)))
            .ToList();
        var found = new Dictionary<string, AssetRecord?>(StringComparer.OrdinalIgnoreCase);
        AssetRecord? Find(string name)
        {
            if (found.TryGetValue(name, out var r)) return r;
            bool Match(AssetRecord t) => t.Kind == AssetKind.Texture && t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
                                         && !PackDetector.InQuarantine(t.Path) && Classifier.IsPreviewableImage(t.Extension);
            return found[name] = nearby.FirstOrDefault(Match)
                   ?? cat.Assets.FirstOrDefault(t => Match(t) && t.PackKey == a.PackKey)
                   ?? cat.Assets.Where(t => Match(t) && !t.IsInContainer).OrderBy(t => t.Path.Length).FirstOrDefault()
                   ?? cat.Assets.FirstOrDefault(Match);
        }
        foreach (var l in lists)
        {
            Dictionary<string, List<string>> map;
            try { map = MaterialList.Parse(File.ReadAllText(view.Paths.Full(l.Path))); }
            catch (Exception) { continue; }
            if (!MaterialList.Covers(map, a.Name, meshes.SelectMany(x => new[] { x.MeshName, x.NodeName }))) continue;
            foreach (var mesh in meshes)
                if (MaterialList.TextureFor(map, a.Name, mesh.MeshName, mesh.NodeName) is { } name && Find(name) is { } t)
                    result[mesh] = t;
            break;
        }
        return result;
    }

    private string DescribeAsset(AssetItem item)
    {
        var a = item.Record;
        var lines = new List<string>
        {
            a.Name,
            $"{a.Kind} · {CatalogueExporter.Bytes(a.Size)}" + (item.Extra.Length > 0 ? " · " + item.Extra : "") +
                (a.SampleRate is int sr ? $" · {sr} Hz · {(a.Channels == 1 ? "mono" : a.Channels == 2 ? "stereo" : a.Channels + " ch")}" : ""),
            "Pack: " + (item.Pack?.Name ?? a.PackKey) + (item.Pack != null ? $" ({item.Pack.Vendor}, licence: {item.Pack.Licence})" : ""),
            "File: " + a.Path,
        };
        if (item.Pack?.LicenceFile is { } lf) lines.Insert(3, "Licence file: " + lf);
        if (a.InnerPath != null) lines.Add("Inside: " + a.InnerPath);
        if (a.Tags.Count > 0) lines.Add("Tags: " + string.Join(", ", a.Tags));
        return string.Join('\n', lines);
    }

    public async Task RequestThumbnail(AssetItem item)
    {
        if (item.ThumbnailRequested || item.View is not { } view) return;
        var paths = view.Paths;
        item.ThumbnailRequested = true;
        var a = item.Record;
        if (a.IsInContainer) return; // pulling every package entry out would be slow; preview shows them
        bool image = Classifier.IsPreviewableImage(a.Extension), model = Classifier.IsPreviewableModel(a.Extension) && a.Kind != AssetKind.Animation;
        if (!image && !model) return;
        await _thumbGate.WaitAsync();
        try
        {
            item.Thumbnail = await Task.Run(() =>
            {
                var cacheFile = ThumbnailFile(a, paths, model);
                if (File.Exists(cacheFile)) return BitmapHelper.Load(cacheFile);
                Bitmap? bmp;
                if (image) bmp = BitmapHelper.Load(paths.Full(a.Path), 128);
                else
                {
                    var m = ModelPreview.Load(paths.Full(a.Path));
                    AttachTextures(m, a, view);
                    bmp = BitmapHelper.ToBitmap(ModelPreview.Render(m, 128, 128, background: 0xFF22262C));
                }
                if (bmp != null) { Directory.CreateDirectory(paths.ThumbsDir); bmp.Save(cacheFile); }
                return bmp;
            });
        }
        catch (Exception) { /* no thumbnail for broken files */ }
        finally { _thumbGate.Release(); }
    }

    // ---------- Selection helpers ----------

    [RelayCommand]
    private void SelectRelated()
    {
        if (Current?.View?.Relations is not { } relations) return;
        // Ids are paths inside one library, so only follow relations within the current item's library.
        var sameLibrary = Selection.Where(s => s.View == Current.View).Select(s => s.Record).ToList();
        if (sameLibrary.Count < Selection.Count) Status = "Selected items from other libraries were left out (related files are found one library at a time).";
        var ids = relations.Closure(sameLibrary, includeSuggested: false).Select(r => r.Id).ToHashSet();
        Ui?.SelectAssets(ids, revealMissing: true);
    }

    /// <summary>Called by the window when related items aren't in the current list: show them all.</summary>
    public void ShowOnly(IEnumerable<string> ids)
    {
        if (Current?.View is not { Catalogue: { } cat } view) return;
        var set = ids.ToHashSet();
        var packs = cat.PackIndex();
        SearchText = "";
        SelectedKind = "All kinds";
        SelectedPack = Packs.FirstOrDefault();
        ++_filterVersion; // a search still running mustn't replace this list when it finishes
        _searchCts?.Cancel();
        ReplaceRows(ListSorting.Sort(cat.Assets.Where(a => set.Contains(a.Id) && !PackDetector.InQuarantine(a.Path)), ListSorting.Parse(SortBy))
            .Select(a => new AssetItem(a, packs.GetValueOrDefault(a.PackKey), view)).ToList());
        ResultCount = $"{Assets.Count} items (selection + what it needs)";
    }

    [RelayCommand]
    private async Task OpenExternally()
    {
        if (Current?.View is not { } v) return;
        var record = Current.Record;
        string? f;
        try { f = await Task.Run(() => ContainerAccess.LocalFile(record, v.Paths)); }
        catch (Exception ex) { Status = $"Can't open {record.Name}: {ex.Message}"; return; }
        if (f == null) { Status = $"Can't find {record.Name} on disk."; return; }
        Status = OpenWithWindows(f);
    }

    /// <summary>
    /// Opens a file in its Windows app. A file type with no app (often .fbx) shows the "How do you want to open this file?"
    /// box instead of failing. Never throws: returns a status line.
    /// </summary>
    public static string OpenWithWindows(string file)
    {
        try
        {
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
            return "Opened " + Path.GetFileName(file);
        }
        catch (System.ComponentModel.Win32Exception) when (OperatingSystem.IsWindows())
        {
            // No app is set for this file type: ask Windows to show its "Open with" box.
            try
            {
                Process.Start(new ProcessStartInfo("rundll32.exe") { ArgumentList = { "shell32.dll,OpenAs_RunDLL", file }, UseShellExecute = false });
                return $"No app is set for {Path.GetExtension(file)} files, so Windows is asking which app to use.";
            }
            catch (Exception ex) { return $"Can't open {Path.GetFileName(file)}: {ex.Message}"; }
        }
        catch (Exception ex) { return $"Can't open {Path.GetFileName(file)}: {ex.Message}"; }
    }

    [RelayCommand]
    private void ShowInExplorer()
    {
        if (Current?.View is not { } v) return;
        Reveal(v.Paths.Full(Current.Record.Path));
    }

    [RelayCommand]
    private async Task PlayAudio()
    {
        if (Current?.View is not { } v) return;
        if (IsPlaying) { _audio.Stop(); IsPlaying = false; return; }
        if (!_audio.IsSupported) { Status = "Audio playback works on Windows."; return; }
        var f = await Task.Run(() => ContainerAccess.LocalFile(Current.Record, v.Paths));
        if (f == null) return;
        try { _audio.Play(f); IsPlaying = true; }
        catch (Exception ex) { Status = "Can't play this file: " + ex.Message; }
    }

    // ---------- Tags ----------

    /// <summary>Saves the tags typed for the selected asset(s). "Vehicle/Car" style sub-tags are fine.</summary>
    [RelayCommand]
    private void SaveTags()
    {
        var targets = Selection.Count > 0 ? Selection.ToList() : Current != null ? new List<AssetItem> { Current } : new();
        if (targets.Count == 0) return;
        var tags = Tags.Parse(EditTags);
        foreach (var t in targets) t.Record.Tags = tags.ToList();
        foreach (var v in targets.Select(t => t.View).Distinct())
            if (v?.Catalogue != null) CatalogueStore.Save(v.Paths, v.Catalogue);
        Status = $"Tags saved on {targets.Count} item(s): {string.Join(", ", tags)}";
        if (Current != null) Details = DescribeAsset(Current);
        ShowSmartTagsOf(Current);
    }

    [RelayCommand]
    private void UseSuggestedTags()
    {
        EditTags = string.Join(", ", Tags.Parse(EditTags + "," + SuggestedTags));
        SuggestedTags = "";
    }

    // ---------- Pack details ----------

    private void LoadPackEditor(PackInfo? p)
    {
        PackEditable = p != null;
        EditName = p?.Name ?? ""; EditVendor = p?.Vendor ?? ""; EditLicence = p?.Licence ?? ""; EditDomain = p?.Domain ?? ""; EditNotes = p?.Notes ?? "";
        EditSourceOnly = p?.IsSourceOnly ?? false;
    }

    [RelayCommand]
    private void SavePack()
    {
        if (SelectedPack is not { Parked: false, Info: { } p, View: { Catalogue: { } cat } view }) return;
        p.Name = EditName.Trim(); p.Vendor = EditVendor.Trim(); p.Licence = EditLicence.Trim(); p.Domain = EditDomain; p.Notes = EditNotes;
        p.UserEdited = true;
        bool sourceChanged = EditSourceOnly != p.IsSourceOnly;
        if (sourceChanged) p.SourceOnly = EditSourceOnly;
        CatalogueStore.Save(view.Paths, cat);
        SelectedPack.Label = p.Name;
        Status = $"Saved details for {p.Name}. Tidy-up will use the new name." +
                 (sourceChanged ? (p.IsSourceOnly ? " Its files are now on the Source page." : " Its files are back in the Library.") : "");
        if (sourceChanged)
        {
            // Nothing moves on disk: only which page lists the files changes.
            view.RefreshSourceKeys();
            RefreshPacks();
            ApplyFilter();
        }
    }

    // ---------- Organise, duplicates, delete list, undo ----------

    [RelayCommand]
    private async Task Organise()
    {
        if (Ui == null || !NeedOneLibrary()) return;
        var plan = OrganisePlanner.Plan(Catalogue, Paths);
        var vm = new OrganiseViewModel(this, plan);
        await Ui.ShowOrganise(vm);
    }

    public async Task ApplyPlan(OrganisePlan plan)
    {
        await RunBusy("Moving files", async ct =>
        {
            var (moved, failures, batch) = await Task.Run(() => OrganisePlanner.Apply(plan, Catalogue!, Paths!, MakeProgress(), ct), ct);
            CatalogueStore.Save(Paths!, Catalogue!);
            AfterCatalogueChanged();
            Status = $"Moved {moved:N0} files." + (failures.Count > 0 ? $" {failures.Count} couldn't move (first: {failures[0].From}: {failures[0].Reason})." : "") + " Use Undo to put them all back.";
        });
    }

    public async Task ExtractArchives(IReadOnlyList<string> archives)
    {
        await RunBusy("Extracting", async ct =>
        {
            int i = 0, files = 0;
            var errors = new List<string>();
            foreach (var z in archives)
            {
                ct.ThrowIfCancellationRequested();
                Status = $"Extracting {++i}/{archives.Count}: {z}";
                Progress = 100.0 * i / archives.Count;
                IsIndeterminate = false;
                try { files += (await Task.Run(() => ArchiveExtractor.Extract(z, Catalogue!, Paths!, null, ct), ct)).Files; }
                catch (Exception ex) when (ex is not OperationCanceledException) { errors.Add($"{z}: {ex.Message}"); }
            }
            var cat = await Task.Run(() => new Scanner(Paths!.Root).Scan(Catalogue, MakeProgress(), ct), ct);
            CatalogueStore.Save(Paths!, cat);
            Catalogue = cat;
            AfterCatalogueChanged();
            Status = $"Extracted {files:N0} files from {archives.Count - errors.Count} archive(s) into _Inbox. Originals moved to _Archives (kept)." +
                     (errors.Count > 0 ? $" {errors.Count} failed: {errors[0]}" : "");
        });
    }

    [RelayCommand]
    private async Task Duplicates()
    {
        if (Ui == null || !NeedOneLibrary()) return;
        DuplicatesViewModel? vm = null;
        await RunBusy("Looking for duplicates", async ct =>
        {
            var groups = await Task.Run(() => DuplicateFinder.FindExact(Catalogue, Paths, MakeProgress(), ct), ct);
            var overlaps = DuplicateFinder.FindPackOverlaps(Catalogue);
            var shared = DuplicateFinder.FindSharedPackageContent(Catalogue);
            CatalogueStore.Save(Paths, Catalogue); // keeps the hashes so next time is quick
            vm = new DuplicatesViewModel(this, groups, overlaps, shared);
            Status = $"{groups.Count:N0} sets of identical files, {overlaps.Count} overlapping packs.";
        });
        if (vm != null) await Ui.ShowDuplicates(vm);
    }

    [RelayCommand]
    private async Task ImportDeleteList()
    {
        if (Ui == null || !NeedOneLibrary()) return;
        var file = await Ui.PickFile("Choose a delete list (.csv, .txt or .json)");
        if (file == null) return;
        await ReviewDeletes(Quarantine.ReadList(file, Catalogue, Paths), Path.GetFileName(file));
    }

    /// <summary>Opens the review page with no suggestions, to see what's in _ToDelete and empty it if wanted.</summary>
    [RelayCommand]
    private async Task ReviewQuarantine()
    {
        if (Paths == null) { Status = _views.Count > 1 ? "Pick one library (not All libraries) from the library menu to do this." : "Choose your library first."; return; }
        await ReviewDeletes(new List<DeleteCandidate>(), "_ToDelete");
    }

    public async Task ReviewDeletes(List<DeleteCandidate> candidates, string source)
    {
        if (Ui == null) return;
        await Ui.ShowDeleteReview(new DeleteReviewViewModel(this, candidates, source));
    }

    public async Task Quarantine_(IEnumerable<DeleteCandidate> approved)
    {
        await RunBusy("Moving to _ToDelete", async ct =>
        {
            var (moved, failures, _) = await Task.Run(() => Quarantine.MoveToQuarantine(approved, Catalogue!, Paths!), ct);
            CatalogueStore.Save(Paths!, Catalogue!);
            AfterCatalogueChanged();
            Status = $"Moved {moved} file(s) to _ToDelete. Nothing is deleted yet; Undo puts them back." + (failures.Count > 0 ? $" {failures.Count} failed." : "");
        });
    }

    public async Task EmptyQuarantine(string typed)
    {
        await RunBusy("Emptying _ToDelete", async ct =>
        {
            int n = await Task.Run(() => Quarantine.EmptyPermanently(Paths!, typed, Catalogue), ct);
            CatalogueStore.Save(Paths!, Catalogue!);
            AfterCatalogueChanged();
            Status = $"Permanently deleted {n} file(s) from _ToDelete.";
        });
    }

    private List<(string Text, DateTime Time, string Label, int Moves)> _undoRows = new();
    public static IReadOnlyList<string> HistorySorts { get; } = new[] { "Newest first", "Oldest first", "Name A to Z", "Most moves first" };
    public IReadOnlyList<string> HistorySortChoices => HistorySorts;
    [ObservableProperty] private string _historySort = HistorySorts[0];

    /// <summary>The History list in the chosen order (newest first unless changed).</summary>
    public List<string> SortedHistory() => (HistorySort switch
    {
        "Oldest first" => _undoRows.OrderBy(r => r.Time),
        "Name A to Z" => _undoRows.OrderBy(r => r.Label, NaturalOrder.Instance).ThenByDescending(r => r.Time),
        "Most moves first" => _undoRows.OrderByDescending(r => r.Moves).ThenByDescending(r => r.Time),
        _ => _undoRows.OrderByDescending(r => r.Time),
    }).Select(r => r.Text).ToList();

    [RelayCommand]
    private async Task Undo()
    {
        if (Ui == null || !NeedOneLibrary()) return;
        var batches = new FileOps(Paths).UndoableBatches();
        if (batches.Count == 0) { Status = "Nothing to undo."; return; }
        _undoRows = batches.Take(50).Select(b => (Text: $"{b.Time:g}  {b.Label}  ({b.Moves} moves)  [{b.Batch}]", b.Time, b.Label, b.Moves)).ToList();
        var pick = await Ui.PickUndo(SortedHistory());
        if (pick == null) return;
        var batch = batches.First(b => pick.EndsWith($"[{b.Batch}]")).Batch;
        await RunBusy("Undoing", async ct =>
        {
            var fails = await Task.Run(() => new FileOps(Paths).Undo(batch, Catalogue), ct);
            Catalogue.RekeyPacks();
            CatalogueStore.Save(Paths, Catalogue);
            AfterCatalogueChanged();
            Status = fails.Count == 0 ? "Undone, everything is back where it was." : $"Undone, but {fails.Count} file(s) couldn't go back: {fails[0].From}: {fails[0].Reason}";
        });
    }

    // ---------- Unity ----------

    [RelayCommand]
    private async Task ChooseUnityProject()
    {
        if (Ui == null) return;
        var picked = await Ui.PickFolder("Choose your Unity project folder (the one that has Assets and ProjectSettings inside)");
        if (picked == null) return;
        var folder = UnityExporter.FindProjectNear(picked);
        if (folder == null)
        {
            Status = $"No single Unity project found in {picked}. Pick the folder that has both Assets and ProjectSettings inside it " +
                     "(in Unity Hub, click the ⋯ next to your project and choose Show in Explorer to find it).";
            return;
        }
        Settings.UnityProject = folder;
        if (!Settings.Projects.Any(p => p.UnityPath != null && AppSettings.SamePath(p.UnityPath, folder)))
            Settings.Projects.Add(new ProjectEntry { Name = LibraryEntry.DefaultName(folder), UnityPath = folder });
        Settings.Save();
        UnityProjectText = folder;
        Status = $"Unity project set to {folder}." + (UnityExporter.HasCompanion(folder) ? "" : " Click Install add-on next.");
    }

    public const string CompanionPath = UnityExporter.CompanionRelPath;

    [RelayCommand]
    private async Task InstallUnityAddon()
    {
        if (Settings.UnityProject == null) { await ChooseUnityProject(); if (Settings.UnityProject == null) return; }
        var dest = Path.Combine(Settings.UnityProject, CompanionPath.Replace('/', Path.DirectorySeparatorChar));
        using var res = typeof(MainViewModel).Assembly.GetManifestResourceStream("AssetLibrarianInbox.cs")!;
        using var sr = new StreamReader(res);
        var text = sr.ReadToEnd();
        if (File.Exists(dest) && File.ReadAllText(dest) == text) { Status = "The Unity add-on is already installed and up to date."; return; }
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        File.WriteAllText(dest, text); // only ever writes this one script file of ours
        Status = $"Installed the Unity add-on at {CompanionPath}. Switch to Unity and let it compile.";
    }

    [ObservableProperty] private bool _isBlendSelected;

    /// <summary>Splits every selected loose .blend into one FBX per model (new files only), then rescans.</summary>
    [RelayCommand] private Task SplitBlendFiles() => SplitModelFiles(new[] { "*.blend" }, "Choose the .blend files to split. You can pick several.");
    [RelayCommand] private Task SplitFbxFiles() => SplitModelFiles(new[] { "*.fbx", "*.obj" }, "Choose the FBX or OBJ files to split. You can pick several.");

    /// <summary>
    /// Tools: saves each model inside the chosen files as its own FBX, in a "(split)" folder next to the file.
    /// The chosen files are not changed. A file holding only one model is left as it is.
    /// </summary>
    private async Task SplitModelFiles(string[] patterns, string title)
    {
        if (Ui == null) return;
        var blender = AssetLibrarian.Core.Blender.BlendSplitter.FindBlender(Settings.BlenderPath);
        if (blender == null) { Status = "Blender wasn't found. Install it from blender.org (free), or set its path in ⚙ Settings."; return; }
        var files = await Ui.PickFiles(title, patterns);
        if (files.Count == 0) return;
        int models = 0, split = 0; var single = new List<string>(); var errors = new List<string>();
        await RunBusy("Splitting with Blender", async ct =>
        {
            int i = 0;
            foreach (var f in files)
            {
                ct.ThrowIfCancellationRequested();
                Status = $"Blender is splitting {Path.GetFileName(f)} ({++i} of {files.Count})...";
                var final = AssetLibrarian.Core.Blender.BlendSplitter.OutputDirFor(f);
                if (Directory.Exists(final) && Directory.EnumerateFileSystemEntries(final).Any()) { errors.Add($"{Path.GetFileName(f)}: already split ({Path.GetFileName(final)} exists)"); continue; }
                // Split into a scratch folder first, so a file holding one model leaves nothing behind.
                var temp = Path.Combine(Path.GetTempPath(), "assetlibrarian-split-" + Guid.NewGuid().ToString("N"));
                try
                {
                    var r = await AssetLibrarian.Core.Blender.BlendSplitter.SplitAsync(blender, f, "auto", ct, temp);
                    if (r.Files.Count <= 1) { single.Add(Path.GetFileName(f)); continue; }
                    Directory.CreateDirectory(final);
                    foreach (var x in Directory.EnumerateFiles(temp)) File.Copy(x, Path.Combine(final, Path.GetFileName(x)), overwrite: false);
                    models += r.Files.Count; split++;
                }
                catch (Exception e) when (e is not OperationCanceledException) { errors.Add(e.Message); }
                finally { try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
            }
        });
        var summary = $"Split {split} file(s) into {models} FBX model(s), each in a \"(split)\" folder next to the original (the originals are unchanged)."
                      + (single.Count > 0 ? $" {single.Count} had only one model, so nothing to split: {string.Join(", ", single.Take(3))}." : "")
                      + (errors.Count > 0 ? $" {errors.Count} failed: {errors[0]}" : "");
        if (split > 0 && Paths != null && files.Any(f => PathSafety.IsInside(f, Paths.Root))) { Status = summary + " Rescanning..."; await Scan(); }
        Status = summary;
    }

    [RelayCommand]
    private async Task SplitAllBlends()
    {
        if (!NeedOneLibrary()) return;
        var blends = AssetLibrarian.Core.Blender.BlendBatch.Candidates(Catalogue);
        if (blends.Count == 0) { Status = "No .blend files to split (ones still inside zips need extracting first)."; return; }
        var blender = AssetLibrarian.Core.Blender.BlendSplitter.FindBlender(Settings.BlenderPath);
        if (blender == null) { Status = "Blender wasn't found. Install it from blender.org, or set its path in ⚙ Settings."; return; }

        AssetLibrarian.Core.Blender.BlendBatchResult? r = null;
        await RunBusy("Splitting .blend files with Blender", async ct =>
        {
            r = await AssetLibrarian.Core.Blender.BlendBatch.RunAsync(blender, blends, Catalogue, Paths, new Progress<string>(m => Status = m), ct);
            CatalogueStore.Save(Paths, Catalogue);
        });
        if (r == null) return;
        await Scan();
        Status = $"Split {r.Split} .blend file(s) into {r.Models} FBX model(s) in _Inbox. The .blend files are in {PackDetector.BlendSourcesFolder} (hidden, kept; ↩ Undo puts them back). Run 🧹 Tidy up next." +
                 (r.AlreadySplit > 0 ? $" {r.AlreadySplit} skipped (already split)." : "") +
                 (r.Errors.Count > 0 ? $" {r.Errors.Count} failed and were left in place: {r.Errors[0]}" : "");
    }

    /// <summary>File types the Import button's menu offers: label → patterns.</summary>
    public static readonly (string Label, string[] Patterns)[] ImportTypes =
    {
        ("Archives (.zip, .rar, .7z)", new[] { "*.zip", "*.rar", "*.7z" }),
        ("Blender files (.blend)", new[] { "*.blend" }),
        ("Unity packages (.unitypackage)", new[] { "*.unitypackage" }),
        ("3D models (.fbx, .obj, .gltf, .glb, .dae)", new[] { "*.fbx", "*.obj", "*.gltf", "*.glb", "*.dae", "*.3ds", "*.stl", "*.ply" }),
        ("Textures and images (.png, .jpg, .tga, .psd...)", new[] { "*.png", "*.jpg", "*.jpeg", "*.tga", "*.psd", "*.tif", "*.tiff", "*.dds", "*.exr", "*.hdr", "*.bmp" }),
        ("Sounds (.wav, .mp3, .ogg, .flac)", new[] { "*.wav", "*.mp3", "*.ogg", "*.flac", "*.aif", "*.aiff", "*.m4a" }),
    };

    /// <summary>"Import…": every file type the app can import, or just one type from the menu.</summary>
    [RelayCommand]
    private async Task ImportFiles(string? type)
    {
        if (Ui == null || !await ReadyForImport()) return;
        var chosen = ImportTypes.FirstOrDefault(t => t.Label == type);
        var patterns = chosen.Patterns ?? ImportTypes.SelectMany(t => t.Patterns).ToArray();
        var what = chosen.Label ?? "anything to import (archives, .blend files, Unity packages, models, textures, sounds)";
        var files = await Ui.PickFiles($"Choose {what}. You can pick several.", patterns);
        if (files.Count == 0) return;

        var archives = files.Where(AssetLibrarian.Core.Import.PackImporter.CanImport).ToList();
        var blends = files.Where(f => f.EndsWith(".blend", StringComparison.OrdinalIgnoreCase)).ToList();
        var loose = files.Except(archives).Except(blends).ToList();
        var blender = blends.Count > 0 ? AssetLibrarian.Core.Blender.BlendSplitter.FindBlender(Settings.BlenderPath) : null;
        await ReviewImports(archives, loose, blends, blender);
    }

    /// <summary>
    /// One import review for everything picked: loose files and .blend files go through their own screens first
    /// (one pack or many; grouping), then every pack joins the same list, so settings can be copied between them.
    /// </summary>
    private async Task ReviewImports(List<string> archives, List<string> loose, List<string> blends, string? blender)
    {
        var done = new List<string>();
        var scratch = new List<string>(); // the app's own temp folders, removed at the end
        var queue = archives.Select(a => (Path.GetFileName(a),
            (Func<AssetLibrarian.Core.Import.PackReview>)(() => AssetLibrarian.Core.Import.PackImporter.Analyse(a, Settings.AuthorAliases)))).ToList();
        try
        {
            if (loose.Count > 0) queue.AddRange(await PrepareLooseFiles(loose, scratch, done));
            if (blends.Count > 0)
            {
                if (blender == null) done.Add($"⚠ {blends.Count} .blend file(s) need Blender (free, blender.org). Install it, or set its path in ⚙ Settings.");
                else queue.AddRange(await PrepareBlendFiles(blender, blends, scratch, done));
            }
            if (queue.Count > 0) queue = await CheckAlreadyImported(queue, done);
            if (queue.Count > 0)
            {
                var vm = new ImportReviewViewModel(this, queue);
                _suppressImportScan = true;
                try { await Ui!.ShowImportReview(vm); }
                finally { _suppressImportScan = false; }
                done.AddRange(vm.Done);
            }
        }
        finally
        {
            foreach (var dir in scratch)
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch (Exception) { } // only the app's own scratch copies
        }
        AfterImportReview(done);
    }

    /// <summary>
    /// Reads every pack (once) and looks for packs imported before. When there are any, one pop-up lists them all with
    /// Skip / Overwrite / Make a copy (Skip to start with). Returns the packs that go on to the review, already read.
    /// </summary>
    private async Task<List<(string, Func<AssetLibrarian.Core.Import.PackReview>)>> CheckAlreadyImported(
        List<(string Label, Func<AssetLibrarian.Core.Import.PackReview> Load)> queue, List<string> done)
    {
        var cat = Catalogue!; var paths = Paths!;
        var read = new (AssetLibrarian.Core.Import.PackReview? Review, AssetLibrarian.Core.Import.DuplicateMatch? Match)[queue.Count];
        bool ran = false, finished = false;
        var token = CancellationToken.None;
        await RunBusy("Checking for packs already in your library", async ct =>
        {
            ran = true; token = ct;
            await Task.Run(() =>
            {
                for (int i = 0; i < queue.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var n = i + 1;
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (!finished) Status = $"Checking for packs already in your library: {n} of {queue.Count}, {queue[n - 1].Label}..."; });
                    try
                    {
                        var r = queue[i].Load();
                        r.SuggestedTags ??= r.Tags.ToList();
                        read[i] = (r, AssetLibrarian.Core.Import.AlreadyImported.Find(r, cat, paths));
                    }
                    catch (Exception e) when (e is not OperationCanceledException) { read[i] = (null, null); } // the review reports it
                }
            }, ct);
        });
        finished = true;
        if (token.IsCancellationRequested) { done.Add("⏭ Import cancelled: nothing changed"); return new(); }
        if (!ran) return queue.Select(q => (q.Label, q.Load)).ToList(); // busy with something else: no check

        var rows = new List<AlreadyImportedRow>();
        for (int i = 0; i < queue.Count; i++)
            if (read[i] is { Review: { } r, Match: { } m }) rows.Add(new AlreadyImportedRow(queue[i].Label, r, m));
        if (ran) Status = rows.Count == 0 ? "None of these packs was imported before." : $"{rows.Count} of {queue.Count} pack(s) were imported before.";
        var skip = new HashSet<AssetLibrarian.Core.Import.PackReview>();
        if (rows.Count > 0)
        {
            var ask = new AlreadyImportedViewModel(rows, queue.Count);
            await Ui!.ShowAlreadyImported(ask);
            if (!ask.Confirmed) { done.Add("⏭ Import cancelled: nothing changed"); return new(); }
            foreach (var row in rows)
            {
                var r = row.Review; var earlier = row.Match.Earlier;
                switch (row.Picked)
                {
                    case AssetLibrarian.Core.Import.DuplicateChoice.Skip:
                        skip.Add(r);
                        done.Add($"⏭ {row.Label}: already in your library as \"{earlier.Name}\", skipped");
                        break;
                    case AssetLibrarian.Core.Import.DuplicateChoice.Overwrite:
                        AssetLibrarian.Core.Import.AlreadyImported.Prefill(r, earlier, paths);
                        r.ReplacePackId = earlier.Id;
                        r.DuplicateNote = $"⚠ Overwrite: the pack \"{earlier.Name}\" you imported before moves to _ToDelete when you import this one (nothing is deleted for good).";
                        break;
                    default:
                        AssetLibrarian.Core.Import.AlreadyImported.Prefill(r, earlier, paths);
                        r.DuplicateNote = $"Make a copy: \"{earlier.Name}\" stays as it is; this one goes in a new folder next to it.";
                        break;
                }
            }
        }
        var next = new List<(string, Func<AssetLibrarian.Core.Import.PackReview>)>();
        for (int i = 0; i < queue.Count; i++)
        {
            if (read[i].Review is { } r) { if (!skip.Contains(r)) next.Add((queue[i].Label, () => r)); }
            else next.Add((queue[i].Label, queue[i].Load)); // couldn't be read: the review says why
        }
        return next;
    }

    /// <summary>Single files: one new pack, one per file, or added to an existing pack. Returns the packs for the review.</summary>
    private async Task<List<(string, Func<AssetLibrarian.Core.Import.PackReview>)>> PrepareLooseFiles(List<string> files, List<string> scratchDirs, List<string> done)
    {
        var cat = Catalogue!; var paths = Paths!;
        var queue = new List<(string, Func<AssetLibrarian.Core.Import.PackReview>)>();
        var ask = new LooseImportViewModel(files, cat.Imported, AssetLibrarian.Core.Import.LooseFiles.SuggestName(files));
        await Ui!.ShowLooseImport(ask);
        if (ask.Outcome == null) { done.Add($"⏭ {files.Count} picked file(s): cancelled, nothing changed"); return queue; }
        var scratch = Path.Combine(paths.TempDir, "loose");
        scratchDirs.Add(scratch);
        var groups = AssetLibrarian.Core.Import.LooseFiles.Split(files, ask.Outcome != "many");
        foreach (var g in groups)
        {
            var name = ask.Outcome == "one" && ask.PackName.Trim().Length > 0 ? ask.PackName.Trim() : AssetLibrarian.Core.Import.LooseFiles.SuggestName(g);
            var list = AssetLibrarian.Core.Import.LooseFiles.Create(name, g, scratch);
            var existing = ask.Outcome == "existing" ? ask.ChosenPack?.Pack : null;
            queue.Add((name, () =>
            {
                var r = AssetLibrarian.Core.Import.PackImporter.Analyse(list, Settings.AuthorAliases);
                if (existing != null && !AssetLibrarian.Core.Import.LooseFiles.UseExistingPack(r, existing, paths))
                    throw new InvalidOperationException($"couldn't find the folder of {existing.Name}");
                return r;
            }));
        }
        return queue;
    }

    /// <summary>Reviews the archives already sitting in the library (e.g. in "~ TO SORT ~"), not the kept ones in _Archives.</summary>
    [RelayCommand]
    private async Task ImportArchivesInLibrary()
    {
        if (Ui == null || !await ReadyForImport()) return;
        var list = Catalogue!.Assets.Where(a => !a.IsInContainer && a.Kind == AssetKind.Archive
                                               && !a.Path.StartsWith(PackDetector.ArchivesFolder + "/", StringComparison.OrdinalIgnoreCase)
                                               && !a.Path.StartsWith(PackDetector.ToDeleteFolder + "/", StringComparison.OrdinalIgnoreCase)
                                               && AssetLibrarian.Core.Import.PackImporter.CanImport(a.Path))
            .OrderBy(a => a.Path).Select(a => Paths!.Full(a.Path)).ToList();
        if (list.Count == 0) { Status = "No zip, rar or 7z files waiting in the library (scan first if you just added some)."; return; }
        await ReviewImports(list, new(), new(), null);
    }

    [RelayCommand]
    private async Task ImportBlendsInLibrary()
    {
        if (Ui == null || !await ReadyForImport()) return;
        var blender = AssetLibrarian.Core.Blender.BlendSplitter.FindBlender(Settings.BlenderPath);
        if (blender == null) { Status = "Blender wasn't found. Install it from blender.org, or set its path in ⚙ Settings."; return; }
        var list = AssetLibrarian.Core.Blender.BlendBatch.Candidates(Catalogue!).Select(a => Paths!.Full(a.Path)).ToList();
        if (list.Count == 0) { Status = "No .blend files waiting in the library (ones inside zips: import the zip first)."; return; }
        await ReviewImports(new(), new(), list, blender);
    }

    /// <summary>
    /// Blender reads each .blend, the grouping screen confirms its parts, and Blender saves the models. Returns the
    /// packs for the review. Their scratch folders stay until the review closes.
    /// </summary>
    private async Task<List<(string, Func<AssetLibrarian.Core.Import.PackReview>)>> PrepareBlendFiles(string blender, List<string> blends, List<string> scratchDirs, List<string> done)
    {
        var queue = new List<(string, Func<AssetLibrarian.Core.Import.PackReview>)>();
        var paths = Paths!;
        foreach (var blend in blends)
        {
            var work = Path.Combine(paths.TempDir, "blend-" + Guid.NewGuid().ToString("N")[..8]); // the app's own scratch folder
            scratchDirs.Add(work);
            AssetLibrarian.Core.Blender.BlendAnalysis? a = null;
            await RunBusy($"Blender is reading {Path.GetFileName(blend)}", async ct => { a = await AssetLibrarian.Core.Blender.BlendPack.AnalyseAsync(blender, blend, work, ct); });
            if (a == null) { done.Add($"⚠ {Path.GetFileName(blend)}: {Status}"); continue; }
            if (a.Parts.Count == 0) { done.Add($"⚠ {Path.GetFileName(blend)}: no models found"); continue; }
            var review = new BlendReviewViewModel(blend, a);
            await Ui!.ShowBlendReview(review);
            if (review.Outcome == "stop") break;
            if (review.Outcome == "skip") { done.Add($"⏭ {Path.GetFileName(blend)}: skipped"); continue; }
            var groups = review.Groups.Select(g => g.Group).Where(g => g.Include).ToList();
            AssetLibrarian.Core.Import.PackReview? pack = null;
            await RunBusy("Blender is saving the models", async ct =>
            {
                var exportDir = Path.Combine(work, "export");
                var files = await AssetLibrarian.Core.Blender.BlendPack.ExportAsync(blender, blend, groups, exportDir, ct);
                pack = await Task.Run(() => AssetLibrarian.Core.Blender.BlendPack.BuildReview(blend, a, groups, files, exportDir,
                    Path.Combine(work, Path.GetFileNameWithoutExtension(blend) + ".zip")), ct);
            });
            if (pack == null) { done.Add($"⚠ {Path.GetFileName(blend)}: {Status}"); continue; }
            var p = pack;
            queue.Add((Path.GetFileName(blend), () => p));
        }
        return queue;
    }

    private bool _suppressImportScan;

    public void AfterImportReview(List<string> done)
    {
        if (_suppressImportScan) return;
        Status = done.Count == 0 ? "Import closed. Nothing was imported." : string.Join("   ", done.TakeLast(3));
        if (done.Any(d => d.StartsWith("✔"))) ScanCommand.Execute(null);
    }

    [RelayCommand]
    private async Task ImportDownloads()
    {
        if (Ui == null) return; if (Paths == null) { Status = _views.Count > 1 ? "Pick one library (not All libraries) from the library menu to do this." : "Choose your library first."; return; }
        var dir = await Ui.PickFolder("Choose the folder your Synty downloads went to (usually Downloads)");
        if (dir == null) return;
        if (AssetLibrarian.Core.Model.PathSafety.IsInside(dir, Paths.Root)) { Status = "Pick a folder outside the library (e.g. Downloads)."; return; }
        var ip = AssetLibrarian.Core.Import.SyntyImport.Plan(dir, Paths);
        if (ip.Plan.Moves.Count == 0)
        {
            Status = $"No Synty downloads found in {dir}." + (ip.Plan.Skipped.Count > 0 ? $" {ip.Plan.Skipped.Count} already in the library." : "") +
                     " Files still downloading (.crdownload) are ignored.";
            return;
        }
        var packs = ip.Plan.Moves.Select(m => m.PackKey).Distinct().Count();
        var vm = new OrganiseViewModel(this, ip.Plan, async _ => await ApplyImport(ip),
            heading: $"Import {ip.Plan.Moves.Count} download(s) as {packs} pack(s)",
            intro: $"Nothing has changed yet. Each pack's ticked files are packed into {AssetLibrarian.Core.Import.SyntyImport.TargetFolder}\\Synty - <pack>.zip " +
                   "with a 'Synty licence.txt' (plus a note if it needs POLYGON Generic). Once a zip checks out, the originals move from " +
                   $"{dir} to {AssetLibrarian.Core.Import.SyntyImport.OriginalsFolder.Replace('/', '\\')} (only emptied if you type DELETE). " +
                   $"{ip.Ignored.Count} other file(s) in that folder are left alone. ↩ Undo moves the originals back. Nothing is deleted.");
        await Ui.ShowOrganise(vm);
    }

    private async Task ApplyImport(AssetLibrarian.Core.Import.SyntyImport.ImportPlan ip)
    {
        (int Moved, List<MoveFailure> Failures) r = default;
        await RunBusy("Importing downloads", async ct =>
        {
            r = await Task.Run(() => AssetLibrarian.Core.Import.SyntyImport.Apply(ip, Paths!, DateTime.Now), ct);
        });
        await Scan();
        Status = $"Packed {r.Moved} download(s) into pack zips in {AssetLibrarian.Core.Import.SyntyImport.TargetFolder}. Next: 🧹 Tidy up… to extract them." +
                 (r.Failures?.Count > 0 ? $" {r.Failures.Count} failed: {r.Failures[0].From}: {r.Failures[0].Reason}" : "");
    }

    // ---------- Catalogue sync ----------

    [RelayCommand]
    private async Task Sync() => await RunBusy("Syncing catalogue", ct => SyncCore(ct, quiet: false));

    /// <summary>
    /// Writes each library's catalogue next to it (.assetlibrarian/export) and, when set up, uploads the catalogues to
    /// YOUR GitHub: every library to the master repo, each project to its own repo or the master repo. Only lists of
    /// assets are uploaded, never the files, and only to the repos named in Settings and on the Projects page.
    /// </summary>
    private async Task SyncCore(CancellationToken ct, bool quiet)
    {
        var libraries = new List<(string Name, Dictionary<string, string> Files)>();
        var catalogues = new Dictionary<string, Catalogue>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Settings.Libraries.Where(l => Directory.Exists(l.Root)))
        {
            var v = await Task.Run(() => LibraryFor(entry.Root), ct);
            if (v?.Catalogue is not { } cat) continue;
            catalogues[entry.Root] = cat;
            var files = await Task.Run(() => CatalogueExporter.Build(cat, new CatalogueExporter.Extras
            {
                Duplicates = DuplicateFinder.GroupKnown(cat),
                Overlaps = DuplicateFinder.FindPackOverlaps(cat),
                Shared = DuplicateFinder.FindSharedPackageContent(cat),
            }), ct);
            CatalogueExporter.WriteTo(v.Paths.ExportDir, files);
            libraries.Add((entry.Name, files));
        }
        var projects = new List<(ProjectEntry, Dictionary<string, string>)>();
        foreach (var p in Settings.Projects.Where(p => p.UnityPath != null && AssetLibrarian.Core.Projects.ProjectApps.IsProject(p.App, p.UnityPath)))
        {
            try
            {
                var m = AssetLibrarian.Core.Projects.ProjectSync.Load(p.UnityPath!);
                projects.Add((p, await Task.Run(() => CatalogueTargets.ProjectFiles(p, m, root => catalogues.GetValueOrDefault(root) ?? LibraryFor(root)?.Catalogue, LibraryLabel), ct)));
            }
            catch (Exception e) when (e is IOException or System.Text.Json.JsonException) { }
        }

        var token = Settings.GetToken();
        var plan = CatalogueTargets.Plan(Settings, libraries, projects);
        if (token == null || plan.Count == 0)
        {
            Status = $"Catalogue written next to each library ({libraries.Count}). To share it with your AI agent, set up the AI catalogue in Settings.";
            return;
        }
        int changed = 0; var problems = new List<string>();
        bool rejected = false;
        foreach (var up in plan)
        {
            if (rejected) { problems.Add($"{up.Owner}/{up.Repo}: skipped, GitHub rejected the token."); continue; }
            Status = $"Uploading catalogue to {up.Owner}/{up.Repo}...";
            try
            {
                var res = await new GitHubSync(up.Owner, up.Repo, Settings.GitHubBranch, token)
                    .PushAsync(up.Files, "Asset catalogue: " + up.Label, new Progress<string>(x => Status = x), ct, up.Folders);
                if (res.Changed) changed++;
            }
            catch (Exception e) when (IsUnauthorized(e))
            {
                // The same token goes to every repo, so the rest would fail too.
                rejected = true;
                problems.Add($"{up.Owner}/{up.Repo}: GitHub rejected the token (expired or revoked). Paste a new one in Settings.");
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                problems.Add($"{up.Owner}/{up.Repo}: {e.Message}");
            }
        }
        if (rejected) _ = Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(TokenRejectedAsync);
        Status = problems.Count > 0
            ? $"Catalogue sync: {plan.Count - problems.Count} of {plan.Count} repo(s) done. Problem: {problems[0]}"
            : changed > 0 ? $"Catalogue synced to {plan.Count} GitHub repo(s), branch {Settings.GitHubBranch}. Your AI agent can read it now."
            : "Catalogue already up to date on GitHub.";
        if (problems.Count == 0 && !plan.Any(p => p.Folders != null) && libraries.Count > 0)
            Status += " Only project lists were uploaded: add a master repo in Settings to share your whole library too.";
    }

    [RelayCommand]
    private async Task OpenSettings()
    {
        if (Ui == null) return;
        await Ui.ShowSettings(new SettingsViewModel(this));
        UnityProjectText = Settings.UnityProject ?? "(none)";
        RefreshProjectChoices();
    }
}
