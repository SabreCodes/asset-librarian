using Velopack.Locators;
using Velopack.Windows;

namespace AssetLibrarian.App.Services;

/// <summary>
/// Desktop and Start menu shortcuts for the installed app. The installer (Setup.exe or the .msi) makes both; these
/// let you turn either off or back on later. Portable copies (the zip) and non-Windows builds have none.
/// Uses Velopack's shortcut helper, the same one the installer uses, so the shortcuts match.
/// </summary>
public static class ShortcutService
{
    public static bool Available
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return false;
            try { var l = VelopackLocator.Current; return !l.IsPortable && l.CurrentlyInstalledVersion != null; }
            catch (Exception) { return false; }
        }
    }

    public static bool Has(ShortcutLocation where)
    {
        if (!Available) return false;
        try
        {
            var l = VelopackLocator.Current;
            return new Shortcuts(l).FindShortcuts(l.ThisExeRelativePath, where).Count > 0;
        }
        catch (Exception) { return false; }
    }

    /// <summary>Adds or removes one shortcut. Returns a problem, or null when it worked.</summary>
    public static string? Set(ShortcutLocation where, bool on)
    {
        if (!Available) return "Shortcuts are only for the installed app.";
        try
        {
            var s = new Shortcuts(VelopackLocator.Current);
            if (on) s.CreateShortcutForThisExe(where); else s.RemoveShortcutForThisExe(where);
            return null;
        }
        catch (Exception e) { return e.Message; }
    }

    /// <summary>Re-applies saved choices at start, in case an update put a removed shortcut back.</summary>
    public static void ApplySaved(bool? desktop, bool? startMenu)
    {
        if (!Available) return;
        if (desktop is { } d && Has(ShortcutLocation.Desktop) != d) Set(ShortcutLocation.Desktop, d);
        if (startMenu is { } m && Has(ShortcutLocation.StartMenuRoot) != m) Set(ShortcutLocation.StartMenuRoot, m);
    }
}
