using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AssetLibrarian.Core.Scanning;

namespace AssetLibrarian.Core.Model;

/// <summary>Where the app keeps its own files inside the library: &lt;root&gt;/.assetlibrarian/</summary>
public sealed class LibraryPaths
{
    public LibraryPaths(string root)
    {
        Root = System.IO.Path.GetFullPath(root);
        AppDir = System.IO.Path.Combine(Root, PackDetector.AppFolder);
    }

    public string Root { get; }
    public string AppDir { get; }
    public string CatalogueFile => System.IO.Path.Combine(AppDir, "catalogue.json.gz");
    public string JournalFile => System.IO.Path.Combine(AppDir, "journal.jsonl");
    public string ThumbsDir => System.IO.Path.Combine(AppDir, "thumbs");
    public string TempDir => System.IO.Path.Combine(AppDir, "temp");
    public string ExportDir => System.IO.Path.Combine(AppDir, "catalogue-export");
    public string InboxDir => System.IO.Path.Combine(Root, PackDetector.InboxFolder);
    public string ArchivesDir => System.IO.Path.Combine(Root, PackDetector.ArchivesFolder);
    public string ToDeleteDir => System.IO.Path.Combine(Root, PackDetector.ToDeleteFolder);

    public string Full(string rel) => System.IO.Path.Combine(Root, rel.Replace('/', System.IO.Path.DirectorySeparatorChar));
    public string Rel(string full) => System.IO.Path.GetRelativePath(Root, full).Replace('\\', '/');

    public void EnsureAppDir()
    {
        var di = Directory.CreateDirectory(AppDir);
        if (OperatingSystem.IsWindows()) di.Attributes |= FileAttributes.Hidden;
    }
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };
    public static readonly JsonSerializerOptions Pretty = new(Options) { WriteIndented = true };
}

public static class CatalogueStore
{
    public static Catalogue? Load(LibraryPaths paths)
    {
        if (!File.Exists(paths.CatalogueFile)) return null;
        using var fs = File.OpenRead(paths.CatalogueFile);
        using var gz = new GZipStream(fs, CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Catalogue>(gz, Json.Options);
    }

    /// <summary>Writes to a temp file then swaps, so a crash mid-save never leaves a broken catalogue.</summary>
    public static void Save(LibraryPaths paths, Catalogue cat)
    {
        paths.EnsureAppDir();
        var tmp = paths.CatalogueFile + ".tmp";
        using (var fs = File.Create(tmp))
        using (var gz = new GZipStream(fs, CompressionLevel.Fastest))
            JsonSerializer.Serialize(gz, cat, Json.Options);
        File.Move(tmp, paths.CatalogueFile, overwrite: true);
    }
}

/// <summary>App settings, stored per Windows user in %APPDATA%\AssetLibrarian\settings.json.</summary>
public sealed class AppSettings
{
    /// <summary>The library that is open (one of <see cref="Libraries"/>), or null when viewing all of them together.</summary>
    public string? LibraryRoot { get; set; }
    /// <summary>Every asset library the app knows about. Each keeps its own catalogue inside its folder.</summary>
    public List<LibraryEntry> Libraries { get; set; } = new();
    /// <summary>True when the Library page shows every library together.</summary>
    public bool ViewAllLibraries { get; set; }
    /// <summary>Projects (e.g. Unity game projects) that assets are sent to.</summary>
    public List<ProjectEntry> Projects { get; set; } = new();
    /// <summary>Set once the first-run setup has been completed.</summary>
    public bool SetupDone { get; set; }
    public string? UnityProject { get; set; }
    /// <summary>Your GitHub account and the repo the catalogue goes to (yours: the app never uploads anywhere else).</summary>
    public string GitHubOwner { get; set; } = "";
    public string GitHubRepo { get; set; } = "";
    /// <summary>Branch the catalogue lives on, in the master repo and in project repos. It has no history in common
    /// with the repo's code, so it never shows up in the code or its ZIP download.</summary>
    public string GitHubBranch { get; set; } = "asset-catalogue";
    /// <summary>Token encrypted with Windows DPAPI (only this Windows user can decrypt it).</summary>
    public string? GitHubTokenProtected { get; set; }
    /// <summary>What GitHub last said about the saved token (never the token itself). Reset when the token changes.</summary>
    public AssetLibrarian.Core.Sync.TokenHealth GitHubTokenHealth { get; set; }
    /// <summary>The saved token's expiry date, as GitHub reported it. Null = none reported or not checked yet.</summary>
    public DateTimeOffset? GitHubTokenExpires { get; set; }
    /// <summary>Day (local, yyyy-MM-dd) the "token expires soon / has expired" pop-up was last shown, so it shows once a day at most.</summary>
    public string? GitHubTokenWarnedOn { get; set; }
    public bool AutoSyncAfterScan { get; set; } = true;
    /// <summary>Put exported loose files under Assets/ThirdParty/&lt;Vendor&gt;/&lt;Pack&gt;/ in Unity.</summary>
    public string UnityExportBase { get; set; } = "Assets/ThirdParty";
    /// <summary>blender.exe used to split .blend files. Empty means find it automatically.</summary>
    public string? BlenderPath { get; set; }
    /// <summary>Desktop / Start menu shortcut wanted (installed app only). Null = leave whatever the installer made.</summary>
    public bool? DesktopShortcut { get; set; }
    public bool? StartMenuShortcut { get; set; }
    /// <summary>"System" (follow Windows), "Light" or "Dark".</summary>
    public string Theme { get; set; } = "System";
    /// <summary>"Windows" (use the Windows accent colour) or one of the app's named accent colours.</summary>
    public string Accent { get; set; } = "Windows";
    /// <summary>Author names seen in readmes mapped to the name you chose for them (e.g. "yughues" → "Nobiax").</summary>
    public Dictionary<string, string> AuthorAliases { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Packs collapsed in the Library and Source lists (library root + "|" + pack key), so they stay collapsed next time.</summary>
    public HashSet<string> CollapsedPacks { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public static string DefaultDir => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AssetLibrarian");
    public static string DefaultFile => System.IO.Path.Combine(DefaultDir, "settings.json");

    public static AppSettings Load(string? file = null)
    {
        file ??= DefaultFile;
        AppSettings s;
        try
        {
            s = File.Exists(file) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(file), Json.Pretty) ?? new() : new();
        }
        catch (JsonException) { s = new(); }
        s.AuthorAliases = new(s.AuthorAliases ?? new(), StringComparer.OrdinalIgnoreCase);
        s.CollapsedPacks = new(s.CollapsedPacks ?? new(), StringComparer.OrdinalIgnoreCase);
        // Older versions only knew one library.
        if (s.LibraryRoot != null && !s.Libraries.Any(l => SamePath(l.Root, s.LibraryRoot)))
            s.Libraries.Insert(0, new LibraryEntry { Name = LibraryEntry.DefaultName(s.LibraryRoot), Root = s.LibraryRoot });
        // ...and one Unity project.
        if (s.UnityProject != null && !s.Projects.Any(p => p.UnityPath != null && SamePath(p.UnityPath, s.UnityProject)))
            s.Projects.Insert(0, new ProjectEntry { Name = LibraryEntry.DefaultName(s.UnityProject), UnityPath = s.UnityProject });
        return s;
    }

    public static bool SamePath(string a, string b) =>
        string.Equals(System.IO.Path.GetFullPath(a).TrimEnd('/', '\\'), System.IO.Path.GetFullPath(b).TrimEnd('/', '\\'),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>Adds a library (or renames it if it's already listed) and returns its entry.</summary>
    public LibraryEntry AddLibrary(string root, string? name = null)
    {
        var e = Libraries.FirstOrDefault(l => SamePath(l.Root, root));
        if (e == null) Libraries.Add(e = new LibraryEntry { Root = System.IO.Path.GetFullPath(root), Name = name ?? LibraryEntry.DefaultName(root) });
        else if (name != null) e.Name = name;
        return e;
    }

    public void Save(string? file = null)
    {
        file ??= DefaultFile;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        File.WriteAllText(file, JsonSerializer.Serialize(this, Json.Pretty));
    }

    public void SetToken(string? token)
    {
        GitHubTokenProtected = Protect(token);
        // A new (or no) token: what was known about the old one no longer applies.
        GitHubTokenHealth = AssetLibrarian.Core.Sync.TokenHealth.Unknown;
        GitHubTokenExpires = null;
        GitHubTokenWarnedOn = null;
    }

    /// <summary>Keeps what GitHub said about the saved token. Unknown (couldn't reach GitHub) keeps the last known state.</summary>
    public void RecordTokenStatus(AssetLibrarian.Core.Sync.TokenHealth health, DateTimeOffset? expires)
    {
        if (health == AssetLibrarian.Core.Sync.TokenHealth.Unknown) return;
        GitHubTokenHealth = health;
        // A rejected token keeps its last known expiry date so Settings can still say when it ran out.
        if (health != AssetLibrarian.Core.Sync.TokenHealth.Rejected) GitHubTokenExpires = expires;
    }

    public string? GetToken() => Unprotect(GitHubTokenProtected);

    /// <summary>Encrypts a secret with Windows DPAPI (only this Windows user can read it back). Null/empty gives null.</summary>
    public static string? Protect(string? secret)
    {
        if (string.IsNullOrWhiteSpace(secret)) return null;
        var bytes = Encoding.UTF8.GetBytes(secret.Trim());
        return OperatingSystem.IsWindows()
            ? "dpapi:" + Convert.ToBase64String(ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser))
            : "plain:" + Convert.ToBase64String(bytes); // dev/test on Linux only
    }

    public static string? Unprotect(string? stored)
    {
        if (stored == null) return null;
        try
        {
            if (stored.StartsWith("dpapi:") && OperatingSystem.IsWindows())
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(stored[6..]), null, DataProtectionScope.CurrentUser));
            if (stored.StartsWith("plain:"))
                return Encoding.UTF8.GetString(Convert.FromBase64String(stored[6..]));
        }
        catch (CryptographicException) { }
        catch (FormatException) { }
        return null;
    }

    // ---------- Smart Tagging's optional AI service: the user's own, nothing is set up by default ----------

    /// <summary>"" (off), <see cref="Organising.AiProviders.OpenAiCompatible"/> or <see cref="Organising.AiProviders.Anthropic"/>.</summary>
    public string AiProvider { get; set; } = "";
    /// <summary>The service's address, e.g. an OpenAI-compatible ".../v1" base URL. Empty uses the provider's standard one where it has one.</summary>
    public string AiEndpoint { get; set; } = "";
    public string AiModel { get; set; } = "";
    /// <summary>The user's API key, encrypted like the GitHub token. Local services (Ollama, LM Studio) need none.</summary>
    public string? AiKeyProtected { get; set; }

    public Organising.AiServiceSettings? AiService() =>
        string.IsNullOrWhiteSpace(AiProvider) || string.IsNullOrWhiteSpace(AiModel) ? null
            : new Organising.AiServiceSettings(AiProvider, AiEndpoint.Trim(), AiModel.Trim(), Unprotect(AiKeyProtected));
}

public sealed class LibraryEntry
{
    public string Name { get; set; } = "";
    public string Root { get; set; } = "";
    public static string DefaultName(string root) =>
        System.IO.Path.GetFileName(System.IO.Path.GetFullPath(root).TrimEnd('/', '\\')).Trim(' ', '~') is { Length: > 0 } n ? n : root;
}

public sealed class ProjectEntry
{
    public string Name { get; set; } = "";
    /// <summary>The project folder, for any app: for Unity the one holding Assets/ and ProjectSettings/, for Godot the one with
    /// project.godot, for Blender or a video editor any folder the user picked. (Named UnityPath so older settings files still load.)</summary>
    public string? UnityPath { get; set; }
    /// <summary>The app this project is for. Older settings files have none: those are Unity projects.</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<AssetLibrarian.Core.Projects.ProjectApp>))]
    public AssetLibrarian.Core.Projects.ProjectApp App { get; set; } = AssetLibrarian.Core.Projects.ProjectApp.Unity;
    /// <summary>The app's name for lists ("Unity", "Godot", "DaVinci Resolve").</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string AppName => AssetLibrarian.Core.Projects.ProjectApps.Info(App).Name;
    /// <summary>GitHub repo ("owner/repo") the project's asset catalogue goes to, on its own branch. Null: the master
    /// catalogue repo (in projects/&lt;name&gt;/).</summary>
    public string? CatalogueRepo { get; set; }
    /// <summary>Include this project in the AI catalogue sync.</summary>
    public bool InCatalogue { get; set; } = true;
    /// <summary>What the project could use: whole libraries, vendors or single packs. Listed in the project's AI catalogue
    /// as "available"; nothing is copied into the project for it. Kept here (app settings), never in the project folder.</summary>
    public List<ProjectSource> Available { get; set; } = new();
}

/// <summary>Something a project can use: a whole library (no vendor, no pack), one vendor in it, or one pack in it.</summary>
public sealed class ProjectSource
{
    /// <summary>Root folder of the library.</summary>
    public string Library { get; set; } = "";
    /// <summary>Every pack by this vendor (when <see cref="PackKey"/> is null).</summary>
    public string? Vendor { get; set; }
    /// <summary>One pack, by its key.</summary>
    public string? PackKey { get; set; }
    /// <summary>The pack's name when it was picked, so the choice still reads well if the pack is gone.</summary>
    public string? PackName { get; set; }

    public bool Covers(string library, PackInfo pack) =>
        AppSettings.SamePath(Library, library)
        && (PackKey != null ? PackKey.Equals(pack.Key, StringComparison.OrdinalIgnoreCase)
            : Vendor == null || Vendor.Equals(pack.Vendor, StringComparison.OrdinalIgnoreCase));

    public bool SameAs(ProjectSource o) =>
        AppSettings.SamePath(Library, o.Library) && string.Equals(Vendor, o.Vendor, StringComparison.OrdinalIgnoreCase)
        && string.Equals(PackKey, o.PackKey, StringComparison.OrdinalIgnoreCase);
}
