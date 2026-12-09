using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetLibrarian.Core.DownloadScripts;

namespace AssetLibrarian.App.ViewModels;

/// <summary>Tools page: browser scripts that download what you own from a store, for the stores whose terms allow it.</summary>
public partial class MainViewModel
{
    public IReadOnlyList<StoreScript> StoreScripts => AssetLibrarian.Core.DownloadScripts.StoreScripts.All;

    [ObservableProperty] private StoreScript? _chosenStore = AssetLibrarian.Core.DownloadScripts.StoreScripts.All[0];
    [ObservableProperty] private string _scriptStatus = "";

    partial void OnChosenStoreChanged(StoreScript? value) => ScriptStatus = "";

    [RelayCommand]
    private async Task CopyStoreScript()
    {
        if (ChosenStore?.Script() is not { } script) { ScriptStatus = "There is no script for this store."; return; }
        if (Ui == null) return;
        await Ui.CopyText(script);
        ScriptStatus = $"Copied the {ChosenStore.Store} script. Paste it into a new Tampermonkey script and save it.";
    }

    [RelayCommand]
    private void OpenStorePage()
    {
        if (ChosenStore == null) return;
        try { Process.Start(new ProcessStartInfo(ChosenStore.Page) { UseShellExecute = true }); }
        catch (Exception e) { ScriptStatus = "Couldn't open the browser: " + e.Message; }
    }
}
