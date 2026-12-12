using AssetLibrarian.Core.Export;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using AssetLibrarian.Core.Scanning;

namespace AssetLibrarian.Core.Projects;

/// <summary>The app a project is for. Saved by name in the settings file, so never renumber these.</summary>
public enum ProjectApp { Unity, Godot, Unreal, Blender, Maya, Premiere, Resolve, Folder }

/// <summary>What the app knows about one kind of project: how to find it, where files go, and how you bring them in.</summary>
public sealed record AppInfo(ProjectApp App, string Name, string Glyph, string PickPrompt, string WhereFilesGo, string HowToUse);

/// <summary>
/// Everything that differs between apps when sending assets to a project. Unity keeps its own exporter (with .meta files and
/// the add-on); every other app gets plain copies in Vendor/Pack/Type folders, only of the kinds of file it can use.
/// </summary>
public static class ProjectApps
{
    public static readonly IReadOnlyList<AppInfo> All = new[]
    {
        new AppInfo(ProjectApp.Unity, "Unity", "🎮",
            "Choose your Unity project folder (the one that has Assets and ProjectSettings inside)",
            "Assets/ThirdParty/<Vendor>/<Pack>/ (Unity packages keep their own paths)",
            "Switch to Unity and it imports the new files. The Asset Librarian add-on (below) selects them for you."),
        new AppInfo(ProjectApp.Godot, "Godot", "🤖",
            "Choose your Godot project folder (the one that has project.godot inside)",
            "ThirdParty/<Vendor>/<Pack>/ inside the project (res://ThirdParty/...)",
            "Switch to Godot and it imports the new files by itself. They show in the FileSystem dock under res://ThirdParty."),
        new AppInfo(ProjectApp.Unreal, "Unreal Engine", "🎬",
            "Choose your Unreal project folder (the one that has the .uproject file inside)",
            "Content/ThirdParty/<Vendor>/<Pack>/",
            "Unreal only turns new files in the Content folder into assets if you switch that on once: Edit > Editor Preferences > " +
            "Loading & Saving > Auto Reimport. Tick Monitor Content Directories, then under Directories to Monitor make sure /Game/ has " +
            "Auto Create Assets ticked. Without it, drag the files from the project's Content/ThirdParty folder into the Content Browser."),
        new AppInfo(ProjectApp.Blender, "Blender", "🟠",
            "Choose a folder for this Blender project (any folder; a new empty one is fine)",
            "<Vendor>/<Pack>/ inside the folder you picked",
            "In Blender, File > Import > FBX (or OBJ, glTF) and pick the file from this folder. .blend files can be opened, or appended " +
            "with File > Append. To see a folder of .blend files in Blender's Asset Browser, add the folder under Edit > Preferences > " +
            "Asset Libraries (Blender 5.2 and later) or File Paths > Asset Libraries (older versions). Only assets marked in those .blend files show there."),
        new AppInfo(ProjectApp.Maya, "Maya", "🔷",
            "Choose your Maya project folder (the one Maya made with File > Set Project, with scenes and sourceimages inside)",
            "Textures in sourceimages/ThirdParty/<Vendor>/<Pack>/, everything else in ThirdParty/<Vendor>/<Pack>/",
            "In Maya, File > Import and pick the file from the project's ThirdParty folder. Textures are in sourceimages, where Maya looks for them."),
        new AppInfo(ProjectApp.Premiere, "Premiere Pro", "🎞",
            "Choose a media folder for this Premiere Pro project (any folder; a new empty one is fine)",
            "<Vendor>/<Pack>/ inside the folder you picked (sounds, video and pictures only)",
            "In Premiere Pro, File > Import, pick the pack's folder and click Import Folder. Premiere makes a bin for it."),
        new AppInfo(ProjectApp.Resolve, "DaVinci Resolve", "🎨",
            "Choose a media folder for this DaVinci Resolve project (any folder; a new empty one is fine)",
            "<Vendor>/<Pack>/ inside the folder you picked (sounds, video and pictures only)",
            "In Resolve, open the Media page, find this folder in the Media Storage panel and drag the pack's folder into the Media Pool. " +
            "The free version of Resolve doesn't let other apps add files for you, so this step is always by hand."),
        new AppInfo(ProjectApp.Folder, "Other app (plain folder)", "📁",
            "Choose the folder to send assets to (any folder; a new empty one is fine)",
            "<Vendor>/<Pack>/ inside the folder you picked",
            "Bring the files in from that folder the way your app normally does."),
    };

    public static AppInfo Info(ProjectApp app) => All.First(a => a.App == app);

    /// <summary>Is <paramref name="dir"/> a project of this app? Apps without a project file accept any existing folder.</summary>
    public static bool IsProject(ProjectApp app, string? dir)
    {
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return false;
        return app switch
        {
            ProjectApp.Unity => UnityExporter.IsUnityProject(dir),
            ProjectApp.Godot => File.Exists(Path.Combine(dir, "project.godot")),
            ProjectApp.Unreal => SafeAny(() => Directory.EnumerateFiles(dir, "*.uproject").Any()),
            _ => true,
        };
    }

    private static bool SafeAny(Func<bool> f)
    {
        try { return f(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// Forgiving picker: the project folder itself, a folder inside it, or a folder with exactly one project one or two levels
    /// down. Null if none or several. Apps without a project file take the folder as picked.
    /// </summary>
    public static string? FindProjectNear(ProjectApp app, string folder)
    {
        if (app == ProjectApp.Unity) return UnityExporter.FindProjectNear(folder);
        var dir = Path.GetFullPath(folder).TrimEnd('\\', '/');
        if (app is not (ProjectApp.Godot or ProjectApp.Unreal)) return Directory.Exists(dir) ? dir : null;
        if (IsProject(app, dir)) return dir;
        var parent = Path.GetDirectoryName(dir);
        if (parent != null && IsProject(app, parent)) return parent; // picked Content/ or a folder in the project
        var found = new List<string>();
        try
        {
            foreach (var child in Directory.EnumerateDirectories(dir))
            {
                if (IsProject(app, child)) { found.Add(child); continue; }
                try { found.AddRange(Directory.EnumerateDirectories(child).Where(c => IsProject(app, c))); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return found.Count == 1 ? found[0] : null;
    }

    /// <summary>Files only Unity can use: its own materials, animations, prefabs, scenes, shaders, scripts and data.</summary>
    public static bool IsUnityOnly(AssetRecord a)
    {
        var ext = Path.GetExtension(a.InnerPath ?? a.Path);
        return a.Kind is AssetKind.AnimatorController or AssetKind.Prefab or AssetKind.Scene or AssetKind.Shader
                   or AssetKind.UnityData or AssetKind.Script or AssetKind.VfxData or AssetKind.UnityPackage
               || (a.Kind == AssetKind.Material && ext.Equals(".mat", StringComparison.OrdinalIgnoreCase))
               || (a.Kind == AssetKind.Animation && ext.Equals(".anim", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Does this app get this file when a pack or asset is sent to it? Unity gets everything (as before).</summary>
    public static bool Accepts(ProjectApp app, AssetRecord a)
    {
        if (app == ProjectApp.Unity) return true;
        if (a.Kind == AssetKind.Archive && !a.IsInContainer) return false; // its files are sent, not the zip itself
        if (IsUnityOnly(a)) return false;
        return app switch
        {
            ProjectApp.Godot => a.Kind is AssetKind.Model or AssetKind.Material or AssetKind.Texture or AssetKind.Audio or AssetKind.Font or AssetKind.Animation,
            ProjectApp.Unreal => a.Kind is AssetKind.Model or AssetKind.Texture or AssetKind.Audio or AssetKind.Animation,
            ProjectApp.Blender or ProjectApp.Maya => a.Kind is AssetKind.Model or AssetKind.Material or AssetKind.Texture or AssetKind.SourceArt or AssetKind.Animation,
            ProjectApp.Premiere or ProjectApp.Resolve => a.Kind is AssetKind.Audio or AssetKind.Video or AssetKind.Texture,
            _ => a.Kind is not (AssetKind.Document or AssetKind.Spreadsheet or AssetKind.Other),
        };
    }

    /// <summary>
    /// Should a whole-pack send include this file? Source files (.blend, .psd, SourceFiles zips) go to the 3D apps that open
    /// them and to plain folders; game engines get the ready-to-use files, as the Library page shows them.
    /// </summary>
    public static bool IncludeInPackSend(ProjectApp app, AssetRecord a, IReadOnlySet<string>? sourcePacks)
    {
        if (!Accepts(app, a)) return false;
        if (app is ProjectApp.Blender or ProjectApp.Maya or ProjectApp.Folder) return true;
        return !SourceFiles.IsSource(a, sourcePacks);
    }

    /// <summary>Where a file goes in the project, relative to the project folder, with '/' separators.</summary>
    public static string TargetFor(ProjectApp app, AssetRecord a, PackInfo? pack, string unityBase = "Assets/ThirdParty")
    {
        if (app == ProjectApp.Unity) return UnityExporter.TargetFor(a, pack, unityBase);
        var vendor = OrganisePlanner.Safe(pack?.Vendor ?? "Unknown");
        var name = OrganisePlanner.Safe(pack?.Name ?? PackDetector.NiceName(a.PackKey));
        var file = OrganisePlanner.Safe(a.Name);
        var type = Classifier.TypeFolder(a.Kind);
        return app switch
        {
            ProjectApp.Godot => $"ThirdParty/{vendor}/{name}/{type}/{file}",
            ProjectApp.Unreal => $"Content/ThirdParty/{vendor}/{name}/{type}/{file}",
            ProjectApp.Maya when a.Kind == AssetKind.Texture => $"sourceimages/ThirdParty/{vendor}/{name}/{file}",
            ProjectApp.Maya => $"ThirdParty/{vendor}/{name}/{type}/{file}",
            _ => $"{vendor}/{name}/{type}/{file}",
        };
    }

    /// <summary>
    /// Targets for a set of files going to an app other than Unity, with no two files on one path: when files with the same
    /// name and kind come from different folders of a pack, all but the first (by id) get their source folder added to the
    /// name, e.g. Tree_01 (Forest).png. The same files always get the same names.
    /// </summary>
    public static Dictionary<string, string> UniqueTargets(IEnumerable<AssetRecord> assets, ProjectApp app, IReadOnlyDictionary<string, PackInfo> packs)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var groups = assets.DistinctBy(a => a.Id, StringComparer.OrdinalIgnoreCase)
            .GroupBy(a => TargetFor(app, a, packs.GetValueOrDefault(a.PackKey)), StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var g in groups) { taken.Add(g.Key); }
        foreach (var g in groups)
        {
            var ordered = g.OrderBy(a => a.Id, StringComparer.OrdinalIgnoreCase).ToList();
            result[ordered[0].Id] = g.Key;
            foreach (var a in ordered.Skip(1))
            {
                var dir = Path.GetDirectoryName(g.Key)!.Replace('\\', '/');
                var stem = Path.GetFileNameWithoutExtension(g.Key);
                var ext = Path.GetExtension(g.Key);
                var src = (a.InnerPath ?? a.Path).Replace('\\', '/');
                var folder = OrganisePlanner.Safe(Path.GetFileName(Path.GetDirectoryName(src)?.Replace('\\', '/') ?? "") is { Length: > 0 } f ? f : "copy");
                var candidate = $"{dir}/{stem} ({folder}){ext}";
                for (int n = 2; taken.Contains(candidate); n++) candidate = $"{dir}/{stem} ({folder} {n}){ext}";
                taken.Add(candidate);
                result[a.Id] = candidate;
            }
        }
        return result;
    }

    /// <summary>The only folder the app ever takes its copies out of again (Remove from project).</summary>
    public static string RemovalRoot(ProjectApp app, string project) => app switch
    {
        ProjectApp.Unity => Path.Combine(project, "Assets"),
        ProjectApp.Unreal => Path.Combine(project, "Content"),
        _ => project,
    };
}
