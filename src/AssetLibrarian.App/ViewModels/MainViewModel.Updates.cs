using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Velopack;
using Velopack.Sources;

namespace AssetLibrarian.App.ViewModels;

/// <summary>
/// Updates (installed copies only, not the portable zip): checks GitHub Releases at start, downloads a new version
/// quietly, then offers "Restart to update". Ignored, it's applied the next time the app opens.
/// </summary>
public partial class MainViewModel
{
    /// <summary>The GitHub repo this copy was built from (its releases are the updates), or null for a local build.</summary>
    public static string? RepoUrl { get; } = typeof(MainViewModel).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
        .OfType<System.Reflection.AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "UpdateRepo")?.Value;
    private UpdateManager? _updates;
    private VelopackAsset? _pending;
    [ObservableProperty] private bool _updateReady;
    [ObservableProperty] private string _updateText = "";

    private bool _updatesWithToken;
    /// <summary>The saved token (encrypted form) when the update manager was made: a new token makes a new manager.</summary>
    private string? _updatesTokenFor;

    private UpdateManager NewUpdateManager(bool useToken = true)
    {
        // Public repos need no token. A private one (e.g. your own fork) uses the GitHub token from Settings, if any.
        _updatesTokenFor = Settings.GitHubTokenProtected;
        string? token = null;
        if (useToken) try { token = Settings.GetToken(); } catch (Exception) { }
        _updatesWithToken = !string.IsNullOrWhiteSpace(token);
        return new UpdateManager(new GithubSource(RepoUrl!, _updatesWithToken ? token : null, false));
    }

    /// <summary>Called once the window is up. Quiet: problems only show when you click Check for updates.</summary>
    public async Task CheckForUpdatesAsync(bool manual = false)
    {
        if (RepoUrl == null) { if (manual) Status = "This copy was built on your PC, so it doesn't update itself."; return; }
        try
        {
            // Rebuilt after the token changes, so a new token is used (also after falling back to no token below).
            if (_updates == null || _updatesTokenFor != Settings.GitHubTokenProtected) _updates = NewUpdateManager();
            if (!_updates.IsInstalled)
            {
                if (manual) Status = "Updates work in the installed app (AssetLibrarian-Setup.exe). This copy runs from the zip, so download new versions from GitHub Releases.";
                return;
            }
            if (_updates.UpdatePendingRestart is { } waiting) { Ready(waiting); return; }
            if (manual) Status = "Checking for updates...";
            UpdateInfo? info;
            try { info = await _updates.CheckForUpdatesAsync(); }
            catch (Exception e) when (_updatesWithToken && IsRejected(e))
            {
                // An expired token makes GitHub refuse even a public repo's releases: try again without it.
                _updates = NewUpdateManager(useToken: false);
                info = await _updates.CheckForUpdatesAsync();
            }
            if (info == null) { if (manual) Status = $"You're on the latest version ({Version})."; return; }
            await _updates.DownloadUpdatesAsync(info);
            Ready(info.TargetFullRelease);
        }
        catch (Exception e)
        {
            if (manual) Status = "Couldn't check for updates: " + Explain(e);
        }
    }

    private void Ready(VelopackAsset asset)
    {
        _pending = asset;
        UpdateText = $"v{asset.Version} is ready";
        UpdateReady = true;
    }

    private static bool IsRejected(Exception e) =>
        IsUnauthorized(e) || e.Message.Contains("401") || e.Message.Contains("Unauthorized");

    private static string Explain(Exception e) =>
        IsRejected(e) ? "GitHub rejected the token in Settings (expired?). Make a new one with Contents: Read."
        : e.Message.Contains("404") || e.Message.Contains("Not Found") ? "GitHub couldn't find the releases. If the app's repo is private, Settings needs a GitHub token that can read it."
        : e.Message;

    [RelayCommand] private Task CheckForUpdates() => CheckForUpdatesAsync(manual: true);

    [RelayCommand]
    private void RestartToUpdate()
    {
        if (_updates == null || _pending == null) return;
        _audio.Stop();
        _updates.ApplyUpdatesAndRestart(_pending);
    }
}
