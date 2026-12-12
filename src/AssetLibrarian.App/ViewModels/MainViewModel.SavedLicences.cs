using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetLibrarian.Core.Organising;

namespace AssetLibrarian.App.ViewModels;

/// <summary>
/// Tools > Licences from a web page: read a licence page (or pasted text, or a saved file), the user names it and ticks
/// any restrictions, and it's saved as a dated copy in _Licenses for the import licence list. Nothing is summarised.
/// </summary>
public partial class MainViewModel
{
    [ObservableProperty] private string _newLicenceUrl = "";
    [ObservableProperty] private string _newLicenceName = "";
    [ObservableProperty] private string _newLicencePaste = "";
    [ObservableProperty] private string _newLicenceStatus = "";
    [ObservableProperty] private bool _newLicenceProblem;
    [ObservableProperty] private string _newLicenceProblemText = "";
    [ObservableProperty] private string _newLicencePreview = "";
    [ObservableProperty] private string _newLicenceHints = "";
    [ObservableProperty] private bool _newLicenceNotCommercial;
    [ObservableProperty] private bool _newLicenceNoChanges;
    [ObservableProperty] private bool _newLicencePersonalOnly;
    [ObservableProperty] private bool _newLicenceReady;
    [ObservableProperty] private string _newLicenceSaveText = "Save licence";
    [ObservableProperty] private string _savedLicencesText = "";
    private LicenceSource? _newLicenceSource;

    public ObservableCollection<SavedLicenceRow> SavedLicenceRows { get; } = new();

    /// <summary>Reloads the list of saved licences for the open library (called when the Tools page opens).</summary>
    public void RefreshSavedLicences()
    {
        SavedLicenceRows.Clear();
        if (Paths == null) { SavedLicencesText = "Open one library (not All libraries) to see its saved licences."; return; }
        var index = SavedLicences.Load(Paths);
        foreach (var l in SavedLicences.Listed(Paths, index)) SavedLicenceRows.Add(new SavedLicenceRow(this, index, l));
        SavedLicencesText = SavedLicenceRows.Count == 0 ? "No saved licences yet." : $"Saved licences in this library ({SavedLicenceRows.Count}):";
    }

    private SavedLicence? ExistingForUrl(Uri url)
    {
        if (Paths == null) return null;
        var index = SavedLicences.Cached(Paths);
        return SavedLicences.Listed(Paths, index).FirstOrDefault(l => SavedLicences.ParseUrl(l.Url) is { } u
            && string.Equals(u.GetLeftPart(UriPartial.Query).TrimEnd('/'), url.GetLeftPart(UriPartial.Query).TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
    }

    partial void OnNewLicenceUrlChanged(string value)
    {
        // A different address means the text read so far is no longer for this page.
        _newLicenceSource = null; NewLicenceReady = false; NewLicencePreview = ""; NewLicenceHints = "";
        UpdateSaveText();
    }

    private void UpdateSaveText()
    {
        var url = SavedLicences.ParseUrl(NewLicenceUrl);
        NewLicenceSaveText = url != null && ExistingForUrl(url) is { } e ? $"Save as a new dated copy of \"{e.Name}\"" : "Save licence";
    }

    [RelayCommand]
    private async Task ReadLicencePage()
    {
        if (!NeedOneLibrary()) return;
        var url = SavedLicences.ParseUrl(NewLicenceUrl);
        if (url == null) { ShowLicenceProblem("Paste the full web address of the licence page first, for example https://example.com/licence."); return; }
        LicenceFetch? got = null;
        await RunBusy("Reading the licence page", async ct => got = await SavedLicences.FetchAsync(url, ct));
        if (got != null) ShowLicenceRead(got);
    }

    [RelayCommand]
    private void UsePastedLicence()
    {
        if (!NeedOneLibrary()) return;
        var url = SavedLicences.ParseUrl(NewLicenceUrl);
        if (url == null) { ShowLicenceProblem("Paste the web address of the page you copied it from into the address box too, so the licence keeps its link."); return; }
        ShowLicenceRead(SavedLicences.FromPaste(NewLicencePaste, url));
    }

    [RelayCommand]
    private async Task PickSavedLicenceFile()
    {
        if (!NeedOneLibrary() || Ui == null) return;
        var url = SavedLicences.ParseUrl(NewLicenceUrl);
        if (url == null) { ShowLicenceProblem("Paste the web address of the page first, so the licence keeps its link. Then pick the saved file."); return; }
        var f = await Ui.PickFile("Choose the saved licence page (PDF, .html or .txt). It is copied; the original stays where it is.");
        if (f == null) return;
        ShowLicenceRead(SavedLicences.FromFile(f));
    }

    private void ShowLicenceProblem(string text)
    {
        NewLicenceProblem = true;
        NewLicenceProblemText = text;
        NewLicenceStatus = "";
        NewLicenceReady = false;
    }

    private void ShowLicenceRead(LicenceFetch got)
    {
        _newLicenceSource = got.Source;
        if (got.Source is not { } src) { ShowLicenceProblem(got.Problem ?? "Couldn't read it."); NewLicencePreview = ""; NewLicenceHints = ""; return; }
        NewLicenceProblem = false;
        NewLicenceReady = true;
        if (src.Text is { } text)
        {
            int words = System.Text.RegularExpressions.Regex.Matches(text, @"\w+").Count;
            NewLicenceStatus = $"Read {words:N0} words ({src.How}). Check below that it's the licence and not a sign-in or error page. Menus and footers are kept as they are.";
            NewLicencePreview = text.Length > 6000 ? text[..6000] + "\n…(the full text is saved)" : text;
            var hints = SavedLicences.Hints(text);
            NewLicenceHints = hints.Count == 0
                ? "The app didn't spot the words non-commercial, no derivatives or personal use in it. That doesn't prove there are no limits: read the terms."
                : "Suggestions only: the page mentions these. Read each one and tick the boxes below yourself if they apply.\n"
                  + string.Join("\n", hints.Select(h => $"• {h.Restriction}? The page says: \"{h.Sentence}\""));
        }
        else
        {
            NewLicenceStatus = $"Got a PDF ({src.How}). It will be saved exactly as it is. The app can't read PDF text, so check the terms yourself and tick any that apply.";
            NewLicencePreview = "";
            NewLicenceHints = "";
        }
        if (string.IsNullOrWhiteSpace(NewLicenceName) && SavedLicences.ParseUrl(NewLicenceUrl) is { } u)
            NewLicenceName = u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host[4..] + " licence" : u.Host + " licence";
        UpdateSaveText();
    }

    [RelayCommand]
    private void SaveNewLicence()
    {
        if (!NeedOneLibrary() || _newLicenceSource is not { } src) return;
        var url = SavedLicences.ParseUrl(NewLicenceUrl);
        if (url == null) { ShowLicenceProblem("The web address isn't valid."); return; }
        var index = SavedLicences.Load(Paths!);
        try
        {
            if (ExistingForUrl(url) is { } existing && SavedLicences.ByName(index, existing.Name) is { } same)
            {
                bool changed = SavedLicences.AddIfChanged(Paths!, index, same, src, DateTime.Now);
                NewLicenceStatus = changed
                    ? $"The text has changed since your last copy, so a new dated copy of \"{same.Name}\" is saved beside the old one. New imports use the new copy; packs you already imported keep the old one. Check its ticks in the list below."
                    : $"Same text as your last copy of \"{same.Name}\": nothing new saved. Last checked now.";
            }
            else
            {
                if (SavedLicences.NameProblem(index, NewLicenceName) is { } p) { ShowLicenceProblem(p); return; }
                var l = SavedLicences.Create(Paths!, index, NewLicenceName, url, src, NewLicenceNotCommercial, NewLicenceNoChanges, NewLicencePersonalOnly, DateTime.Now);
                NewLicenceStatus = $"Saved \"{l.Name}\" in _Licenses. It's now in the licence list when you import a pack.";
                NewLicenceName = ""; NewLicencePaste = "";
                NewLicenceNotCommercial = NewLicenceNoChanges = NewLicencePersonalOnly = false;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        { ShowLicenceProblem("Couldn't save it: " + e.Message); return; }
        NewLicenceProblem = false;
        _newLicenceSource = null; NewLicenceReady = false; NewLicencePreview = ""; NewLicenceHints = "";
        Status = NewLicenceStatus;
        RefreshSavedLicences();
        UpdateSaveText();
    }

    internal async Task CheckSavedLicence(SavedLicenceRow row)
    {
        if (!NeedOneLibrary()) return;
        if (SavedLicences.ParseUrl(row.Licence.Url) is not { } url) { row.Message = "Its web address isn't valid."; return; }
        LicenceFetch? got = null;
        await RunBusy($"Checking {row.Licence.Name} for changes", async ct => got = await SavedLicences.FetchAsync(url, ct));
        if (got == null) return;
        if (got.Source is not { } src)
        {
            row.Message = (got.Problem ?? "Couldn't read the page.")
                + "\nTo check it by hand: put the same web address in the box above, paste the text (or pick the saved file), and save. A new dated copy is only made if the text changed.";
            return;
        }
        try
        {
            var index = SavedLicences.Load(Paths!);
            if (SavedLicences.ByName(index, row.Licence.Name) is not { } l) { RefreshSavedLicences(); return; }
            bool changed = SavedLicences.AddIfChanged(Paths!, index, l, src, DateTime.Now);
            var msg = changed
                ? "The terms page has changed. A new dated copy is saved beside the old one; new imports use it, packs already imported keep theirs. Read it and check the ticks."
                : "No change since your last copy.";
            RefreshSavedLicences();
            if (SavedLicenceRows.FirstOrDefault(r => r.Licence.Id == l.Id) is { } fresh) fresh.Message = msg;
            Status = $"{l.Name}: {msg}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { row.Message = "Couldn't save the new copy: " + e.Message; }
    }

    internal void RemoveSavedLicence(SavedLicenceRow row)
    {
        if (!NeedOneLibrary()) return;
        var problem = SavedLicences.Remove(Paths!, Catalogue, row.Licence, out _);
        if (problem != null) { row.Message = problem; return; }
        Status = $"Moved \"{row.Licence.Name}\" to {SavedLicences.BinFolder}. Undo on the History page brings it back.";
        RefreshSavedLicences();
    }

    internal void SaveLicenceIndex(SavedLicenceIndex index)
    {
        if (Paths == null) return;
        try { SavedLicences.Save(Paths, index); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Status = "Couldn't save the licence list: " + e.Message; }
    }

    internal void OpenLibraryFile(string rel)
    {
        if (Paths == null) return;
        try { Process.Start(new ProcessStartInfo(Paths.Full(rel)) { UseShellExecute = true }); }
        catch (Exception e) { Status = $"Couldn't open {rel}: {e.Message}"; }
    }

    internal void OpenWebPage(string url)
    {
        if (SavedLicences.ParseUrl(url) is not { } u) return;
        try { Process.Start(new ProcessStartInfo(u.ToString()) { UseShellExecute = true }); }
        catch (Exception e) { Status = $"Couldn't open the page: {e.Message}"; }
    }
}

/// <summary>One saved licence in the Tools list: name, ticks and buttons. Changes are saved straight away.</summary>
public partial class SavedLicenceRow : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly SavedLicenceIndex _index;
    public SavedLicence Licence { get; }

    public SavedLicenceRow(MainViewModel main, SavedLicenceIndex index, SavedLicence l)
    {
        _main = main; _index = index; Licence = l;
        _name = l.Name; _notCommercial = l.NotCommercial; _noChanges = l.NoChanges; _personalOnly = l.PersonalUseOnly; _offerOnImport = l.OfferOnImport;
        var copies = main.Paths != null ? SavedLicences.Present(main.Paths, l) : l.Snapshots;
        Copies = copies.OrderByDescending(c => c.SavedOn).Select(c => new LicenceCopyRow(main, c)).ToList();
        Info = $"{l.Url}\n{copies.Count} cop{(copies.Count == 1 ? "y" : "ies")} saved" + (l.LastChecked is { } lc ? $", last checked {lc:d MMM yyyy}" : "");
    }

    public string Info { get; }
    public List<LicenceCopyRow> Copies { get; }
    public string? Warning => Licence.Warning;
    public bool HasWarning => Licence.Warning != null;

    [ObservableProperty] private string _name;
    [ObservableProperty] private bool _notCommercial;
    [ObservableProperty] private bool _noChanges;
    [ObservableProperty] private bool _personalOnly;
    [ObservableProperty] private bool _offerOnImport;
    [ObservableProperty] private string _message = "";

    partial void OnNotCommercialChanged(bool value) { Licence.NotCommercial = value; Saved(); }
    partial void OnNoChangesChanged(bool value) { Licence.NoChanges = value; Saved(); }
    partial void OnPersonalOnlyChanged(bool value) { Licence.PersonalUseOnly = value; Saved(); }
    partial void OnOfferOnImportChanged(bool value) { Licence.OfferOnImport = value; Saved(); }

    private void Saved()
    {
        _main.SaveLicenceIndex(_index);
        OnPropertyChanged(nameof(Warning)); OnPropertyChanged(nameof(HasWarning));
    }

    [RelayCommand]
    private void Rename()
    {
        if (Name.Trim() == Licence.Name) return;
        if (SavedLicences.NameProblem(_index, Name, Licence) is { } p) { Message = p; return; }
        var old = Licence.Name;
        Licence.Name = Name.Trim();
        _main.SaveLicenceIndex(_index);
        OnPropertyChanged(nameof(Warning));
        Message = $"Renamed. Packs you already imported still show \"{old}\" as their licence name; their licence file is the same.";
    }

    [RelayCommand] private Task CheckForChanges() => _main.CheckSavedLicence(this);
    [RelayCommand] private void OpenPage() => _main.OpenWebPage(Licence.Url);
    [RelayCommand] private void Remove() => _main.RemoveSavedLicence(this);
}

/// <summary>One dated copy of a saved licence, with a button to open it.</summary>
public partial class LicenceCopyRow
{
    private readonly MainViewModel _main;
    public LicenceSnapshot Copy { get; }
    public LicenceCopyRow(MainViewModel main, LicenceSnapshot c) { _main = main; Copy = c; }
    public string Label => $"{Copy.SavedOn:d MMM yyyy HH:mm}: {Path.GetFileName(Copy.File)}";
    [RelayCommand] private void Open() => _main.OpenLibraryFile(Copy.File);
}
