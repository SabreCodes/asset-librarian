using System.Reflection;

namespace AssetLibrarian.Core.DownloadScripts;

/// <summary>A store the app can give a browser download script for, or explain why it can't.</summary>
public sealed record StoreScript(
    string Store,
    string Page,          // where to run the script
    string Steps,         // what the user does, step by step
    string? ResourceName, // embedded .user.js, null when there is no script
    string Terms,         // what the store's terms say about scripted downloads
    string? Warning = null) // shown in red when using the script could break the store's terms
{
    public bool HasWarning => Warning != null;

    public bool Available => ResourceName != null;

    public string? Script()
    {
        if (ResourceName == null) return null;
        using var s = typeof(StoreScript).Assembly.GetManifestResourceStream("script." + ResourceName);
        if (s == null) return null;
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }
}

public static class StoreScripts
{
    private const string TampermonkeySetup =
        "1. Install the Tampermonkey extension in Chrome, Edge or Firefox (tampermonkey.net).\n" +
        "2. Tampermonkey > Dashboard > Settings: set Config mode to Advanced. Under Downloads, set Download Mode to " +
        "'Browser API' (accept the browser's prompt) and add the file types listed at the top of the script to Whitelisted File Extensions.\n" +
        "3. Tampermonkey > Create a new script. Delete what's there, paste the script (Copy script below), then File > Save.\n";

    public static IReadOnlyList<StoreScript> All { get; } = new[]
    {
        new StoreScript("itch.io", "https://itch.io/my-purchases",
            TampermonkeySetup +
            "4. Make an API key at https://itch.io/user/settings/api-keys (you can revoke it there any time).\n" +
            "5. On any itch.io page, click the Tampermonkey icon > 'itch.io: set my API key' and paste it.\n" +
            "6. Choose 'itch.io: dry run (list only)' and check the list in the Console (F12), then 'itch.io: download everything'.\n" +
            "Files go to Downloads\\itch.io\\<creator>\\<title>\\. Import them from there.",
            "itchio.user.js",
            "itch.io's terms don't mention scripts or bots. The script waits between downloads so it stays gentle on the site."),
        new StoreScript("Kenney", "https://kenney.nl/assets",
            TampermonkeySetup +
            "4. Open kenney.nl/assets (or one category to get only those packs).\n" +
            "5. Click the Tampermonkey icon > 'Kenney: dry run (list only)', check the Console (F12), then 'Kenney: download these packs'.\n" +
            "Files go to Downloads\\Kenney\\<pack>\\. Kenney also sells 'All-in-1' (kenney.itch.io/kenney-game-assets): everything in one download, and it supports him.",
            "kenney.user.js",
            "Kenney's assets are CC0 (public domain) and his site has no rule against scripts."),
        new StoreScript("Synty", "https://syntystore.com/account", "Use the download buttons on your Synty Store downloads page, then 'Synty downloads' above to pack them.", null,
            "Not offered: Synty's Terms of Service (section 12) forbid using the site to 'spider, crawl, or scrape'."),
        new StoreScript("Unity Asset Store", "https://assetstore.unity.com", "Use Unity's Package Manager (Window > Package Manager > My Assets).", null,
            "Not offered: the Asset Store terms (section 3.3) forbid accessing the store 'through any automated means', including scripts."),
        new StoreScript("Fab", "https://www.fab.com/library", "Use the download buttons in Fab's My Library, or the Epic Games Launcher.", null,
            "Not offered: Fab's terms (section 1.8) say Fab must be accessed through interfaces Epic provides or approves, and ban scripts and crawlers."),
        new StoreScript("Humble Bundle", "https://www.humblebundle.com/home/library", "Use the download buttons in your Humble library.", null,
            "Not offered: Humble Bundle's terms forbid 'using any automated system' to access the service."),
    };
}
