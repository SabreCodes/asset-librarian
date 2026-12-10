using AssetLibrarian.Core.Sync;

namespace AssetLibrarian.App.ViewModels;

/// <summary>
/// Keeps an eye on the saved GitHub token: reads its expiry date from GitHub's replies, warns
/// <see cref="TokenExpiry.WarnDays"/> days ahead, and says so with a pop-up when it has expired or GitHub rejects it.
/// Only the expiry date and state are stored; the token is never logged or shown.
/// </summary>
public partial class MainViewModel
{
    /// <summary>GitHub's page listing your fine-grained tokens, where an old one can be regenerated.</summary>
    public const string TokenListUrl = "https://github.com/settings/personal-access-tokens";

    private bool _tokenPopUpOpen;

    /// <summary>Asks GitHub about the saved token (quietly: offline is fine), keeps the answer, then warns if needed.</summary>
    public async Task CheckTokenAsync(bool warn = true)
    {
        string? token;
        try { token = Settings.GetToken(); } catch (Exception) { return; }
        if (token == null) return;
        try
        {
            var status = await new GitHubSync("", "", Settings.GitHubBranch, token).CheckTokenAsync();
            Settings.RecordTokenStatus(status.Health, status.Expires);
            Settings.Save();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
        {
            // Offline: the date saved last time still counts below.
        }
        if (warn) await WarnAboutTokenAsync();
    }

    /// <summary>A sync or upload got 401 from GitHub: remember it and tell the user.</summary>
    public async Task TokenRejectedAsync()
    {
        Settings.RecordTokenStatus(TokenHealth.Rejected, null);
        Settings.Save();
        await WarnAboutTokenAsync();
    }

    /// <summary>Shows the pop-up when the token has expired, was rejected, or runs out within a week. Once a day at most.</summary>
    public async Task WarnAboutTokenAsync()
    {
        if (Ui == null || _tokenPopUpOpen || Settings.GitHubTokenProtected == null) return;
        var now = DateTimeOffset.Now;
        var health = Settings.GitHubTokenHealth;
        var expires = Settings.GitHubTokenExpires;
        if (!TokenExpiry.NeedsAttention(health, expires, now)) return;
        var today = now.ToString("yyyy-MM-dd");
        if (Settings.GitHubTokenWarnedOn == today) return;
        Settings.GitHubTokenWarnedOn = today;
        Settings.Save();

        string title, message;
        if (TokenExpiry.HasExpired(health, expires, now))
        {
            title = "Your GitHub token has expired";
            message = (health == TokenHealth.Rejected
                    ? "GitHub rejected the token saved in Settings. It has expired or was revoked."
                    : "The GitHub token saved in Settings has expired.")
                + " Until you add a new one, the AI catalogue can't upload to GitHub.\n\n"
                + "To fix it: on GitHub, open the token and click Regenerate token (or make a new one), copy it, then paste it in Settings > AI catalogue > Token and click Save.\n\n"
                + "Don't use the AI catalogue any more? Click Forget saved token in Settings and this won't show again.";
        }
        else
        {
            title = "Your GitHub token expires soon";
            message = TokenExpiry.Describe(health, expires, now)
                + "\n\nWhen it runs out, the AI catalogue stops uploading to GitHub. To renew it: on GitHub, open the token and click Regenerate token, copy the new one, then paste it in Settings > AI catalogue > Token and click Save.";
        }

        _tokenPopUpOpen = true;
        try
        {
            // Another pop-up already open (only one can show at a time): the Settings line still says it.
            if (await Ui.Ask(title, message, "Open GitHub's token page", "Later"))
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(TokenListUrl) { UseShellExecute = true }); }
                catch (Exception e) { Status = "Couldn't open the browser: " + e.Message + " Go to " + TokenListUrl; }
                Ui.Navigate("settings");
            }
        }
        catch (Exception) { }
        finally { _tokenPopUpOpen = false; }
    }

    private static bool IsUnauthorized(Exception e) =>
        e is HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized };
}
