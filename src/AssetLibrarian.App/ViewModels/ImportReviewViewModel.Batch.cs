using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetLibrarian.Core.Import;

namespace AssetLibrarian.App.ViewModels;

public enum SlotState { Waiting, Imported, Skipped, Failed }

/// <summary>One pack in the import: read when first needed, with the choices made for it kept on its review.</summary>
public partial class PackSlot : ObservableObject
{
    public PackSlot(string label, Func<PackReview> load) { Label = label; Load = load; }
    public string Label { get; }
    public Func<PackReview> Load { get; }
    public PackReview? Review { get; set; }
    public SlotState State { get; set; }
    /// <summary>The last thing that happened to it (a copy note, an import result, an error).</summary>
    public string? Note { get; set; }

    /// <summary>Ticked in the batch list: settings are copied to it, and its copied licence is confirmed with the others.</summary>
    [ObservableProperty] private bool _picked;
    /// <summary>The pack open on the review screen: the one settings are copied from.</summary>
    [ObservableProperty] private bool _isCurrent;

    public bool CanPick => !IsCurrent && State == SlotState.Waiting && Review != null;
    public string Title => Review is { } r && r.Name.Length > 0 ? r.Name : Label;
    public string Detail => Review == null ? Label : $"{Label}  ·  {Review.Vendor}  ·  {Review.Domain}";

    public string StatusText => State switch
    {
        SlotState.Imported => "✔ Imported",
        SlotState.Skipped => "⏭ Skipped",
        SlotState.Failed => "⚠ " + (Note ?? "Couldn't be imported"),
        _ when Review == null => "Not read yet",
        _ when IsCurrent && Review.Blocker == null => "Open now (settings are copied from this pack) · ready",
        _ when IsCurrent => "Open now (settings are copied from this pack) · needs a look: " + Review.Blocker,
        _ when BatchSettings.NeedsLicenceTick(Review) && Warning != null => "Needs a look: the copied licence is in red, tick it only if you're sure",
        _ when BatchSettings.NeedsLicenceTick(Review) => "Waiting for its licence tick",
        _ when Review.Blocker is { } b => "Needs a look: " + b,
        _ => "Ready",
    };
    public bool IsWaiting => State == SlotState.Waiting;
    public bool IsReady => State == SlotState.Waiting && Review != null && Review.Blocker == null;
    public bool HasProblem => State == SlotState.Failed || (State == SlotState.Waiting && Review != null && Review.Blocker != null);

    public string LicenceText => Review is not { } r ? ""
        : BatchSettings.HasOwnLicence(r) ? $"Licence: its own file, {Path.GetFileName(r.LicenceFromFile ?? r.LicenceEntry)}" + (r.Licence is "Unknown" or "" ? "" : $" ({r.Licence})")
        : r.LicenceCopiedFrom != null ? $"Licence: {(r.CopiedLicenceName ?? r.Licence)}, copied from {r.LicenceCopiedFrom}"
        : r.LicenceConfirmed ? $"Licence: {r.Licence}" : "No licence yet";
    /// <summary>Red: terms that look non-commercial, no-derivatives or personal-use only.</summary>
    public string? Warning => Review is { } r && State == SlotState.Waiting ? BatchSettings.Warning(r) : null;
    public bool ShowLicenceTick => Review is { } r && State == SlotState.Waiting && r.LicenceCopiedFrom != null && !BatchSettings.HasOwnLicence(r);

    /// <summary>This pack's own "I confirm" tick for a copied licence.</summary>
    public bool LicenceConfirmed
    {
        get => Review?.LicenceConfirmed ?? false;
        set { if (Review != null && Review.LicenceConfirmed != value) { Review.LicenceConfirmed = value; RefreshStatus(); Changed?.Invoke(); } }
    }

    /// <summary>Set by the import review: a tick here can make the pack ready, so the "Import all" button is worked out again.</summary>
    public Action? Changed { get; set; }

    partial void OnIsCurrentChanged(bool value) => RefreshStatus();

    public void RefreshStatus()
    {
        if (!CanPick && Picked) Picked = false;
        foreach (var n in new[] { nameof(StatusText), nameof(Title), nameof(Detail), nameof(IsReady), nameof(HasProblem), nameof(LicenceText),
                     nameof(Warning), nameof(ShowLicenceTick), nameof(LicenceConfirmed), nameof(CanPick), nameof(Note), nameof(IsWaiting) })
            OnPropertyChanged(n);
    }
}

/// <summary>A setting that can be copied, with its tick box on the batch screen.</summary>
public partial class SharedSettingChoice : ObservableObject
{
    public SharedSettingChoice(SharedSetting setting, string label, string tip) { Setting = setting; Label = label; Tip = tip; }
    public SharedSetting Setting { get; }
    public string Label { get; }
    public string Tip { get; }
    [ObservableProperty] private bool _ticked = true;
}

public partial class ImportReviewViewModel
{
    /// <summary>Every pack in this import, in order.</summary>
    public ObservableCollection<PackSlot> Slots { get; } = new();
    [ObservableProperty] private bool _hasSeveral;

    // ---------- A licence copied from another pack ----------

    [ObservableProperty] private bool _copiedConfirmed;
    [ObservableProperty] private string? _copiedLicenceText;
    [ObservableProperty] private string? _copiedLicenceExcerpt;

    private void ShowCopiedLicence(PackReview r)
    {
        if (r.CopiedLicence == null) { CopiedLicenceText = null; CopiedLicenceExcerpt = null; return; }
        CopiedLicenceText = $"Licence copied from {r.LicenceCopiedFrom}: {r.CopiedLicenceName}" + (r.Licence is "Unknown" or "" ? "" : $" ({r.Licence})")
                            + ". Check it applies to this pack too, then tick to confirm.";
        var t = System.Text.Encoding.UTF8.GetString(r.CopiedLicence, 0, Math.Min(r.CopiedLicence.Length, 1500));
        CopiedLicenceExcerpt = t.Length >= 1500 ? t + "\n..." : t;
    }

    /// <summary>"Don't use it": drops the copied licence from this pack.</summary>
    [RelayCommand]
    private void ClearCopiedLicence()
    {
        if (Review is not { } r) return;
        r.CopiedLicence = null; r.CopiedLicenceName = null; r.LicenceCopiedFrom = null; r.LicenceConfirmed = false;
        _copiedConfirmed = false; OnPropertyChanged(nameof(CopiedConfirmed));
        ShowCopiedLicence(r);
        Refresh();
    }

    // ---------- The batch screen ----------

    [ObservableProperty] private bool _isBatchOpen;
    [ObservableProperty] private bool _isReadingAll;
    [ObservableProperty] private double _readProgress;
    [ObservableProperty] private string _readText = "";
    [ObservableProperty] private string _batchMessage = "";
    [ObservableProperty] private string _batchSourceText = "";
    [ObservableProperty] private string _importAllText = "Import all ready packs";
    [ObservableProperty] private bool _canImportAll;

    public ObservableCollection<SharedSettingChoice> SettingChoices { get; } =
        new(BatchSettings.Choices.Select(c => new SharedSettingChoice(c.Setting, c.Label, c.Tip)));

    /// <summary>"Use these settings for other packs…": reads every pack (once), then shows the list.</summary>
    [RelayCommand]
    private async Task OpenBatch()
    {
        Refresh();
        BatchMessage = "";
        BatchSourceText = Review is { } r ? $"Copy settings from \"{r.Name}\" (the pack open now). To copy a different pack's settings, open it from the list and come back." : "";
        IsBatchOpen = true;
        await ReadAll();
        UpdateBatch();
    }

    /// <summary>Reads every pack not read yet, off the screen thread, with a progress bar. Big archives take a while.</summary>
    private async Task ReadAll()
    {
        var todo = Slots.Where(s => s.Review == null && s.State == SlotState.Waiting).ToList();
        if (todo.Count == 0) return;
        IsReadingAll = true;
        try
        {
            for (int i = 0; i < todo.Count; i++)
            {
                var slot = todo[i];
                ReadText = $"Reading pack {i + 1} of {todo.Count}: {slot.Label}";
                ReadProgress = 100.0 * i / todo.Count;
                try { slot.Review = await Task.Run(slot.Load); slot.Review.SuggestedTags ??= slot.Review.Tags.ToList(); }
                catch (Exception ex)
                {
                    slot.State = SlotState.Failed;
                    slot.Note = $"Couldn't read it ({ex.Message})";
                    _done.Add($"⚠ {slot.Label}: couldn't read it ({ex.Message})");
                }
                slot.RefreshStatus();
            }
        }
        finally { IsReadingAll = false; ReadProgress = 100; }
    }

    private void UpdateBatch()
    {
        if (Review is { } src && _index >= 0 && Slots[_index].State == SlotState.Waiting)
            BatchSourceText = $"Copy settings from \"{src.Name}\" (the pack open now). To copy a different pack's settings, open it from the list and come back.";
        foreach (var s in Slots) s.RefreshStatus();
        int ready = Slots.Count(s => s.IsReady);
        int waiting = Slots.Count(s => s.State == SlotState.Waiting);
        ImportAllText = ready == 0 ? "Nothing ready to import yet" : ready == waiting ? $"✔ Import all {ready} pack(s)" : $"✔ Import the {ready} ready pack(s)";
        CanImportAll = ready > 0 && !_busy && !IsReadingAll;
    }

    private void WatchSlots() { foreach (var s in Slots) s.Changed = UpdateBatch; }

    [RelayCommand] private void PickAll() { foreach (var s in Slots.Where(s => s.CanPick)) s.Picked = true; }
    [RelayCommand] private void PickNone() { foreach (var s in Slots) s.Picked = false; }

    /// <summary>Copies the ticked settings from the pack open now to every ticked pack. Nothing on disk changes.</summary>
    [RelayCommand]
    private void ApplyToPicked()
    {
        Refresh();
        if (Review is not { } from) return;
        var what = SettingChoices.Where(c => c.Ticked).Select(c => c.Setting).ToList();
        var targets = Slots.Where(s => s.Picked && s.CanPick).ToList();
        if (what.Count == 0) { BatchMessage = "Tick at least one setting to copy."; return; }
        if (targets.Count == 0) { BatchMessage = "Tick the packs to copy the settings to."; return; }
        int notes = 0;
        foreach (var slot in targets)
        {
            var n = BatchSettings.Apply(from, slot.Review!, what);
            slot.Note = n.Count > 0 ? string.Join(" ", n) : null;
            notes += n.Count;
            slot.RefreshStatus();
        }
        BatchMessage = $"Copied {what.Count} setting(s) from \"{from.Name}\" to {targets.Count} pack(s)."
                       + (what.Contains(SharedSetting.Licence) ? " Each copied licence still needs its tick: check them, then press \"Confirm licence for ticked packs\" or tick each one." : "")
                       + (notes > 0 ? $" {notes} note(s) below." : "");
        UpdateBatch();
    }

    /// <summary>Ticks the copied licence of every ticked pack, except packs whose terms look restricted (red).</summary>
    [RelayCommand]
    private void ConfirmPickedLicences()
    {
        var picked = Slots.Where(s => s.Picked && s.Review != null).ToList();
        if (picked.Count == 0) { BatchMessage = "Tick the packs whose copied licence you've checked."; return; }
        var (ok, left) = BatchSettings.ConfirmCopied(picked.Select(s => s.Review!));
        BatchMessage = ok == 0 && left == 0 ? "None of the ticked packs has a copied licence waiting to be confirmed."
            : $"Confirmed the copied licence for {ok} pack(s)." + (left > 0 ? $" {left} pack(s) in red were left: their terms look non-commercial or no-derivatives, so tick those one by one if you're sure." : "");
        UpdateBatch();
    }

    /// <summary>Opens a pack on the review screen (files, previews, licence). The batch list is one click away.</summary>
    [RelayCommand]
    private void OpenSlot(PackSlot? slot)
    {
        if (slot == null || slot.State != SlotState.Waiting) return;
        Refresh();
        if (!EnsureLoaded(slot)) { UpdateBatch(); return; }
        Show(Slots.IndexOf(slot));
        IsBatchOpen = false;
    }

    [RelayCommand]
    private void SkipSlot(PackSlot? slot)
    {
        if (slot == null || slot.State != SlotState.Waiting) return;
        slot.State = SlotState.Skipped;
        _done.Add($"⏭ {slot.Label}: skipped");
        slot.RefreshStatus();
        if (slot.IsCurrent) Next();
        if (IsBatchOpen) UpdateBatch();
    }

    [RelayCommand]
    private void CloseBatch()
    {
        IsBatchOpen = false;
        if (_index >= 0 && Slots[_index].State == SlotState.Waiting) Show(_index); // shows anything copied or confirmed since
        else Next();
    }

    /// <summary>
    /// Imports every ready pack, one after another. A pack that fails is noted and the rest carry on. Packs that still
    /// need something stay in the list.
    /// </summary>
    [RelayCommand]
    private async Task ImportAll()
    {
        Refresh();
        var ready = Slots.Where(s => s.IsReady).ToList();
        if (ready.Count == 0) return;
        _busy = true; CanImportAll = false; OnPropertyChanged(nameof(CanImport));
        int ok = 0, failed = 0;
        foreach (var slot in ready)
        {
            BatchMessage = $"Importing {ok + failed + 1} of {ready.Count}: {slot.Title}";
            if (await ImportOne(slot)) ok++;
            else if (_main.Status.Contains("cancelled", StringComparison.OrdinalIgnoreCase))
            {
                BatchMessage = "Stopped. Packs already imported stay imported.";
                break;
            }
            else
            {
                failed++;
                slot.State = SlotState.Failed;
                _done.Add($"⚠ {slot.Title}: {slot.Note}");
                slot.RefreshStatus();
            }
        }
        _busy = false;
        OnPropertyChanged(nameof(CanImport));
        int left = Slots.Count(s => s.State == SlotState.Waiting);
        if (left == 0) { Finish(); return; }
        BatchMessage = (BatchMessage.StartsWith("Stopped") ? BatchMessage + " " : "") + $"Imported {ok} pack(s)." + (failed > 0 ? $" {failed} failed (see the list)." : "") + $" {left} pack(s) still need something: open them, or skip them.";
        UpdateBatch();
        if (_index >= 0 && Slots[_index].State != SlotState.Waiting)
        {
            // The pack that was open was imported: open the next one waiting, but stay on the list.
            var next = Slots.FirstOrDefault(s => s.State == SlotState.Waiting && s.Review != null);
            if (next != null) Show(Slots.IndexOf(next));
            UpdateBatch();
        }
    }
}
