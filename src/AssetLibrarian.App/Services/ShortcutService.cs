using Velopack.Locators;

namespace AssetLibrarian.App.Services;

public enum ShortcutPlace { Desktop, StartMenu }

/// <summary>
/// Desktop and Start menu shortcuts for the installed app. The installer (Setup.exe or the .msi) makes them; these let
/// you turn either off or back on later. Portable copies (the zip) and non-Windows builds have none.
/// Shortcuts are written with Windows' own shell (WScript.Shell), and point at the installer's launcher, so they keep
/// working after updates. Only shortcuts that start this app are ever removed.
/// </summary>
public static class ShortcutService
{
    private const string Name = "Asset Librarian.lnk";

    public static bool Available
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return false;
            try { var l = VelopackLocator.Current; return !l.IsPortable && l.CurrentlyInstalledVersion != null; }
            catch (Exception) { return false; }
        }
    }

    private static string Folder(ShortcutPlace where) => Environment.GetFolderPath(where == ShortcutPlace.Desktop
        ? Environment.SpecialFolder.DesktopDirectory : Environment.SpecialFolder.Programs);

    /// <summary>
    /// What a shortcut should start: the launcher in the install folder (it opens the newest version), else this exe.
    /// Installed layout: &lt;install&gt;\AssetLibrarian.exe (launcher) and &lt;install&gt;\current\AssetLibrarian.exe.
    /// </summary>
    public static string Target(string processPath)
    {
        var dir = Path.GetDirectoryName(processPath) ?? "";
        if (Path.GetFileName(dir).Equals("current", StringComparison.OrdinalIgnoreCase))
        {
            var launcher = Path.Combine(Path.GetDirectoryName(dir) ?? dir, Path.GetFileName(processPath));
            if (File.Exists(launcher)) return launcher;
        }
        return processPath;
    }

    private static string? Exe => Environment.ProcessPath;

    private static dynamic Shell() =>
        Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("Windows' shortcut helper isn't available."))!;

    /// <summary>Shortcuts in that folder that start this app (whatever they're called).</summary>
    private static List<string> Find(ShortcutPlace where)
    {
        var found = new List<string>();
        if (Exe is not { } exe) return found;
        var folder = Folder(where);
        if (!Directory.Exists(folder)) return found;
        var targets = new[] { exe, Target(exe) };
        var shell = Shell();
        foreach (var lnk in Directory.EnumerateFiles(folder, "*.lnk"))
        {
            try
            {
                string target = shell.CreateShortcut(lnk).TargetPath;
                if (targets.Any(t => string.Equals(Path.GetFullPath(t), string.IsNullOrEmpty(target) ? "" : Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)))
                    found.Add(lnk);
            }
            catch (Exception) { /* not readable: not ours */ }
        }
        return found;
    }

    public static bool Has(ShortcutPlace where)
    {
        if (!Available) return false;
        try { return Find(where).Count > 0; }
        catch (Exception) { return false; }
    }

    /// <summary>Adds or removes one shortcut. Returns a problem, or null when it worked.</summary>
    public static string? Set(ShortcutPlace where, bool on)
    {
        if (!Available) return "Shortcuts are only for the installed app.";
        if (Exe is not { } exe) return "Couldn't tell where the app is installed.";
        try
        {
            var existing = Find(where);
            if (on)
            {
                if (existing.Count > 0) return null;
                var folder = Folder(where);
                Directory.CreateDirectory(folder);
                var target = Target(exe);
                // Never overwrite: a different shortcut with the same name gets "Asset Librarian (2).lnk" beside it.
                var file = Path.Combine(folder, Name);
                for (int i = 2; File.Exists(file); i++)
                    file = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(Name)} ({i}).lnk");
                var link = Shell().CreateShortcut(file);
                link.TargetPath = target;
                link.WorkingDirectory = Path.GetDirectoryName(target);
                link.IconLocation = exe + ",0";
                link.Description = "Asset Librarian";
                link.Save();
            }
            else foreach (var lnk in existing) File.Delete(lnk); // only shortcuts that start this app
            return null;
        }
        catch (Exception e) { return e.Message; }
    }

    /// <summary>Re-applies saved choices at start, in case an update put a removed shortcut back.</summary>
    public static void ApplySaved(bool? desktop, bool? startMenu)
    {
        if (!Available) return;
        if (desktop is { } d && Has(ShortcutPlace.Desktop) != d) Set(ShortcutPlace.Desktop, d);
        if (startMenu is { } m && Has(ShortcutPlace.StartMenu) != m) Set(ShortcutPlace.StartMenu, m);
    }
}
