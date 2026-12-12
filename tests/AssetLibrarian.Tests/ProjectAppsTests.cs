using System.Text;
using System.Text.Json;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using AssetLibrarian.Core.Projects;
using AssetLibrarian.Core.Scanning;
using AssetLibrarian.Core.Sync;

namespace AssetLibrarian.Tests;

/// <summary>Sending to apps other than Unity, and sending a whole pack (Packs page right-click).</summary>
public class ProjectAppsTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "al-apps-" + Guid.NewGuid().ToString("N"));
    private string Lib => Path.Combine(_tmp, "lib");
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch (IOException) { } }

    private static string G(char c) => new(c, 32);

    /// <summary>A library with one loose pack (Kenney Cars: models, a texture, a sound, a readme, a Unity prefab) and one
    /// Unity package pack (Synty Town).</summary>
    private (LibraryPaths, Catalogue, RelationFinder) Setup()
    {
        var pack = Path.Combine(Lib, "3D", "Kenney", "Cars");
        Directory.CreateDirectory(Path.Combine(pack, "Models"));
        Directory.CreateDirectory(Path.Combine(pack, "Textures"));
        Directory.CreateDirectory(Path.Combine(pack, "Audio"));
        File.WriteAllText(Path.Combine(pack, "Models", "Car.obj"), "mtllib Car.mtl\nv 0 0 0\n");
        File.WriteAllText(Path.Combine(pack, "Models", "Car.mtl"), "newmtl a\nmap_Kd ../Textures/Paint.png\n");
        File.WriteAllText(Path.Combine(pack, "Models", "Car.prefab"), "%YAML 1.1\n");
        File.WriteAllBytes(Path.Combine(pack, "Textures", "Paint.png"), new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(pack, "Audio", "Horn.wav"), Encoding.ASCII.GetBytes("RIFF----WAVE"));
        File.WriteAllText(Path.Combine(pack, "readme.txt"), "Thanks for downloading");
        var synty = Path.Combine(Lib, "3D", "Synty", "Town");
        Directory.CreateDirectory(synty);
        PackageContentsTests.MakePackage(Path.Combine(synty, "Town.unitypackage"),
            (G('a'), "Assets/Synty/Town/Models/House.fbx", Encoding.UTF8.GetBytes("fbx-bytes")),
            (G('b'), "Assets/Synty/Town/Textures/Town_Texture_01.png", new byte[] { 1, 2, 3, 4 }),
            (G('c'), "Assets/Synty/Town/Prefabs/House.prefab", Encoding.UTF8.GetBytes("%YAML")));
        var cat = new Scanner(Lib).Scan(null);
        return (new LibraryPaths(Lib), cat, new RelationFinder(cat));
    }

    private string MakeProject(ProjectApp app)
    {
        var dir = Path.Combine(_tmp, app.ToString() + "Game");
        Directory.CreateDirectory(dir);
        switch (app)
        {
            case ProjectApp.Unity: Directory.CreateDirectory(Path.Combine(dir, "Assets")); Directory.CreateDirectory(Path.Combine(dir, "ProjectSettings")); break;
            case ProjectApp.Godot: File.WriteAllText(Path.Combine(dir, "project.godot"), "config_version=5\n"); break;
            case ProjectApp.Unreal: File.WriteAllText(Path.Combine(dir, "Game.uproject"), "{}"); Directory.CreateDirectory(Path.Combine(dir, "Content")); break;
        }
        return dir;
    }

    private static PackInfo Pack(Catalogue cat, string name) => cat.Packs.Single(p => p.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
    private static List<string> Files(string dir) => Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
        .Select(f => Path.GetRelativePath(dir, f).Replace('\\', '/')).OrderBy(x => x).ToList();

    [Fact]
    public void Finds_godot_and_unreal_projects_and_takes_any_folder_for_the_rest()
    {
        var godot = MakeProject(ProjectApp.Godot);
        var unreal = MakeProject(ProjectApp.Unreal);
        Assert.True(ProjectApps.IsProject(ProjectApp.Godot, godot));
        Assert.False(ProjectApps.IsProject(ProjectApp.Godot, unreal));
        Assert.True(ProjectApps.IsProject(ProjectApp.Unreal, unreal));
        Assert.Equal(unreal, ProjectApps.FindProjectNear(ProjectApp.Unreal, Path.Combine(unreal, "Content")));
        Assert.Equal(godot, ProjectApps.FindProjectNear(ProjectApp.Godot, _tmp)); // one Godot project one level down
        Assert.Equal(_tmp, ProjectApps.FindProjectNear(ProjectApp.Blender, _tmp));
        Assert.False(ProjectApps.IsProject(ProjectApp.Blender, Path.Combine(_tmp, "missing")));
    }

    [Fact]
    public void Godot_gets_plain_copies_without_meta_files_or_unity_only_files()
    {
        var (paths, cat, rel) = Setup();
        File.WriteAllText(Path.Combine(Lib, "3D", "Kenney", "Cars", "Models", "Car.obj.meta"), "guid: x");
        var proj = MakeProject(ProjectApp.Godot);
        var m = ProjectSync.Load(proj);
        var car = cat.Assets.Single(a => a.Name == "Car.obj");
        var r = ProjectSync.Link(proj, m, paths, cat, new[] { car }, a => ProjectSync.Needs(a, cat, rel), app: ProjectApp.Godot);
        Assert.Empty(r.Problems);
        var files = Files(proj);
        Assert.Contains("ThirdParty/Kenney/Cars/Models/Car.obj", files);
        Assert.Contains(files, f => f.EndsWith("/Paint.png") && f.StartsWith("ThirdParty/Kenney/Cars/"));
        Assert.DoesNotContain(files, f => f.EndsWith(".meta"));
        Assert.DoesNotContain(files, f => f.Contains("AssetLibrarianInbox")); // no Unity add-on requests
        Assert.Contains(ProjectSync.ManifestName, files);
        var link = Assert.Single(ProjectSync.Load(proj).Links);
        Assert.Equal("In Godot (3 file(s))", ProjectSync.Status(proj, link, true, app: "Godot").Text);
    }

    [Fact]
    public void Whole_pack_to_unity_is_one_link_and_remove_then_put_back_round_trips()
    {
        var (paths, cat, _) = Setup();
        var proj = MakeProject(ProjectApp.Unity);
        var pack = Pack(cat, "Cars");
        var m = ProjectSync.Load(proj);
        var r = ProjectSync.LinkPack(proj, m, paths, cat, pack);
        Assert.Empty(r.Problems);
        var link = Assert.Single(ProjectSync.Load(proj).Links);
        Assert.True(link.IsPack);
        Assert.Equal("", link.AssetId);
        Assert.Null(ProjectSync.Resolve(link, cat));
        Assert.Equal(6, r.Written); // all six files: Unity gets everything, prefab and readme included
        foreach (var c in link.Copies) Assert.True(File.Exists(Path.Combine(proj, c.Rel)), c.Rel);

        // Sending it again writes nothing and still has one link.
        var again = ProjectSync.LinkPack(proj, m, paths, cat, pack);
        Assert.Equal(0, again.Written);
        Assert.Single(ProjectSync.Load(proj).Links);

        var plan = ProjectSync.PlanRemoval(proj, m, m.Links.ToList());
        Assert.Equal(6, plan.ToMove.Count);
        var (moved, batch, problems) = ProjectSync.Remove(proj, m, plan, paths);
        Assert.Empty(problems);
        Assert.Equal(6, moved);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(proj, "Assets"), "*", SearchOption.AllDirectories));
        Assert.StartsWith(paths.ToDeleteDir, batch);
        Assert.Empty(ProjectSync.Load(proj).Links);

        var (restored, putBackProblems) = ProjectSync.PutBack(batch);
        Assert.Empty(putBackProblems);
        Assert.Equal(6, restored);
        var back = Assert.Single(ProjectSync.Load(proj).Links);
        Assert.Equal(pack.Key, back.PackKey);
    }

    [Fact]
    public void Whole_unity_package_pack_to_unity_unpacks_every_entry_with_meta_files()
    {
        var (paths, cat, _) = Setup();
        var proj = MakeProject(ProjectApp.Unity);
        var m = ProjectSync.Load(proj);
        var r = ProjectSync.LinkPack(proj, m, paths, cat, Pack(cat, "Town"));
        Assert.Empty(r.Problems);
        Assert.Empty(r.PackagesToOpen);
        Assert.True(File.Exists(Path.Combine(proj, "Assets/Synty/Town/Models/House.fbx")));
        Assert.True(File.Exists(Path.Combine(proj, "Assets/Synty/Town/Models/House.fbx.meta")));
        Assert.True(File.Exists(Path.Combine(proj, "Assets/Synty/Town/Prefabs/House.prefab")));
    }

    [Fact]
    public void Unity_package_pack_to_blender_folder_gives_plain_files_only()
    {
        var (paths, cat, _) = Setup();
        var folder = Path.Combine(_tmp, "BlenderStuff");
        Directory.CreateDirectory(folder);
        var m = ProjectSync.Load(folder);
        var r = ProjectSync.LinkPack(folder, m, paths, cat, Pack(cat, "Town"), app: ProjectApp.Blender);
        Assert.Empty(r.Problems);
        var files = Files(folder);
        Assert.Contains("Synty/Town/Models/House.fbx", files);
        Assert.Contains("Synty/Town/Textures/Town_Texture_01.png", files);
        Assert.DoesNotContain(files, f => f.EndsWith(".meta") || f.EndsWith(".prefab") || f.EndsWith(".unitypackage"));
        Assert.Equal("fbx-bytes", File.ReadAllText(Path.Combine(folder, "Synty/Town/Models/House.fbx")));
        var link = Assert.Single(m.Links);
        Assert.All(link.Copies, c => Assert.NotNull(c.SourceId)); // each copy knows the library asset it came from
    }

    [Fact]
    public void Same_named_files_from_different_folders_both_arrive_and_keep_their_names_on_put_back()
    {
        var (paths, _, rel) = Setup();
        var other = Path.Combine(Lib, "3D", "Kenney", "Cars", "Trucks", "Textures");
        Directory.CreateDirectory(other);
        File.WriteAllBytes(Path.Combine(other, "Paint.png"), new byte[] { 0x89, 0x50, 0x4E, 0x47, 9, 9 });
        var cat = new Scanner(Lib).Scan(null);
        var folder = Path.Combine(_tmp, "Blend");
        Directory.CreateDirectory(folder);
        var m = ProjectSync.Load(folder);
        ProjectSync.LinkPack(folder, m, paths, cat, Pack(cat, "Cars"), app: ProjectApp.Blender);
        var textures = Files(folder).Where(f => f.Contains("/Textures/")).ToList();
        Assert.Equal(2, textures.Count);
        Assert.Contains("Kenney/Cars/Textures/Paint.png", textures);
        Assert.Contains("Kenney/Cars/Textures/Paint (Textures).png", textures);
        File.Delete(Path.Combine(folder, "Kenney/Cars/Textures/Paint (Textures).png"));
        var r = ProjectSync.Sync(folder, m, _ => (paths, cat), (a, _, c) => ProjectSync.Needs(a, c, rel), app: ProjectApp.Blender);
        Assert.Equal(1, r.Written);
        Assert.Equal(textures, Files(folder).Where(f => f.Contains("/Textures/")).ToList());
    }

    [Fact]
    public void Unity_package_files_sent_to_unity_know_their_library_entry_so_deleting_the_pack_finds_them()
    {
        var (paths, cat, _) = Setup();
        var proj = MakeProject(ProjectApp.Unity);
        var m = ProjectSync.Load(proj);
        ProjectSync.LinkPack(proj, m, paths, cat, Pack(cat, "Town"));
        var copies = m.Links.Single().Copies.Where(c => !c.Rel.EndsWith(".meta")).ToList();
        Assert.NotEmpty(copies);
        var townIds = cat.Assets.Where(a => a.PackKey == Pack(cat, "Town").Key).Select(a => a.Id).ToHashSet();
        Assert.All(copies, c => Assert.Contains(c.SourceId!, townIds));
    }

    [Fact]
    public void Several_packs_to_one_project_are_one_link_each_and_removing_one_leaves_the_other()
    {
        var (paths, cat, _) = Setup();
        var proj = MakeProject(ProjectApp.Unity);
        var m = ProjectSync.Load(proj);
        foreach (var pack in new[] { Pack(cat, "Cars"), Pack(cat, "Town") }) ProjectSync.LinkPack(proj, m, paths, cat, pack);
        Assert.Equal(2, ProjectSync.Load(proj).Links.Count);
        var town = m.Links.Single(l => l.Name.Contains("Town"));
        var plan = ProjectSync.PlanRemoval(proj, m, new[] { town });
        ProjectSync.Remove(proj, m, plan, paths);
        Assert.False(File.Exists(Path.Combine(proj, "Assets/Synty/Town/Models/House.fbx")));
        var cars = Assert.Single(ProjectSync.Load(proj).Links);
        foreach (var c in cars.Copies) Assert.True(File.Exists(Path.Combine(proj, c.Rel)), c.Rel);
    }

    [Fact]
    public void Video_editors_get_only_sound_video_and_pictures()
    {
        var (paths, cat, _) = Setup();
        var folder = Path.Combine(_tmp, "Edit");
        Directory.CreateDirectory(folder);
        var pack = Pack(cat, "Cars");
        var (count, bytes, notUsed) = ProjectSync.PackSendSize(cat, pack.Key, ProjectApp.Premiere);
        Assert.Equal(2, count);           // Horn.wav and Paint.png
        Assert.Equal(4, notUsed);         // two models' files, the prefab and the readme
        Assert.True(bytes > 0);
        ProjectSync.LinkPack(folder, ProjectSync.Load(folder), paths, cat, pack, app: ProjectApp.Premiere);
        Assert.Equal(new[] { ProjectSync.ManifestName, "Kenney/Cars/Audio/Horn.wav", "Kenney/Cars/Textures/Paint.png" }.OrderBy(x => x), Files(folder));
    }

    [Fact]
    public void Maya_textures_go_to_sourceimages_and_unreal_files_go_to_content()
    {
        var (paths, cat, _) = Setup();
        var maya = Path.Combine(_tmp, "MayaProj");
        Directory.CreateDirectory(maya);
        ProjectSync.LinkPack(maya, ProjectSync.Load(maya), paths, cat, Pack(cat, "Cars"), app: ProjectApp.Maya);
        Assert.True(File.Exists(Path.Combine(maya, "sourceimages/ThirdParty/Kenney/Cars/Paint.png")));
        Assert.True(File.Exists(Path.Combine(maya, "ThirdParty/Kenney/Cars/Models/Car.obj")));

        var unreal = MakeProject(ProjectApp.Unreal);
        ProjectSync.LinkPack(unreal, ProjectSync.Load(unreal), paths, cat, Pack(cat, "Cars"), app: ProjectApp.Unreal);
        Assert.True(File.Exists(Path.Combine(unreal, "Content/ThirdParty/Kenney/Cars/Models/Car.obj")));
        Assert.False(File.Exists(Path.Combine(unreal, "Content/ThirdParty/Kenney/Cars/Models/Car.mtl"))); // Unreal doesn't use .mtl
    }

    [Fact]
    public void Never_overwrites_and_never_takes_out_a_file_the_user_put_there()
    {
        var (paths, cat, _) = Setup();
        var folder = Path.Combine(_tmp, "Edit");
        var mine = Path.Combine(folder, "Kenney", "Cars", "Audio", "Horn.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(mine)!);
        File.WriteAllText(mine, "my own horn");
        var m = ProjectSync.Load(folder);
        var r = ProjectSync.LinkPack(folder, m, paths, cat, Pack(cat, "Cars"), app: ProjectApp.Resolve);
        Assert.Equal("my own horn", File.ReadAllText(mine));
        Assert.Equal(1, r.AlreadyThere);
        var link = Assert.Single(m.Links);
        Assert.DoesNotContain(link.Copies, c => c.Rel.EndsWith("Horn.wav"));
        var plan = ProjectSync.PlanRemoval(folder, m, m.Links.ToList());
        ProjectSync.Remove(folder, m, plan, paths, ProjectApp.Resolve);
        Assert.True(File.Exists(mine));
        Assert.False(File.Exists(Path.Combine(folder, "Kenney/Cars/Textures/Paint.png")));
        Assert.True(File.Exists(ProjectSync.ManifestPath(folder))); // the links file is never moved
    }

    [Fact]
    public void Removing_from_unreal_only_touches_the_content_folder()
    {
        var (paths, cat, _) = Setup();
        var proj = MakeProject(ProjectApp.Unreal);
        var m = ProjectSync.Load(proj);
        ProjectSync.LinkPack(proj, m, paths, cat, Pack(cat, "Cars"), app: ProjectApp.Unreal);
        // A tampered links file that points outside Content is refused for that file.
        File.WriteAllText(Path.Combine(proj, "Game.uproject"), "{}");
        m.Links[0].Copies.Add(new ProjectCopy { Rel = "Game.uproject", Size = 2, Sha256 = ProjectSync.Sha256(Path.Combine(proj, "Game.uproject")) });
        var plan = ProjectSync.PlanRemoval(proj, m, m.Links.ToList());
        var (_, _, problems) = ProjectSync.Remove(proj, m, plan, paths, ProjectApp.Unreal);
        Assert.Contains(problems, p => p.StartsWith("Game.uproject"));
        Assert.True(File.Exists(Path.Combine(proj, "Game.uproject")));
        Assert.True(Directory.Exists(Path.Combine(proj, "Content")));
    }

    [Fact]
    public void Put_back_missing_files_restores_a_whole_pack()
    {
        var (paths, cat, rel) = Setup();
        var folder = Path.Combine(_tmp, "Blend");
        Directory.CreateDirectory(folder);
        var m = ProjectSync.Load(folder);
        ProjectSync.LinkPack(folder, m, paths, cat, Pack(cat, "Cars"), app: ProjectApp.Blender);
        var obj = Path.Combine(folder, "Kenney/Cars/Models/Car.obj");
        File.Delete(obj);
        Assert.Equal(LinkState.MissingInUnity, ProjectSync.Status(folder, m.Links[0], true).State);
        var r = ProjectSync.Sync(folder, m, _ => (paths, cat), (a, _, c) => ProjectSync.Needs(a, c, rel), app: ProjectApp.Blender);
        Assert.Equal(1, r.Written);
        Assert.True(File.Exists(obj));
    }

    [Fact]
    public void Old_settings_without_an_app_load_as_unity_and_the_app_is_saved_by_name()
    {
        var old = JsonSerializer.Deserialize<ProjectEntry>("{\"Name\":\"Game\",\"UnityPath\":\"C:/Game\"}", Json.Options)!;
        Assert.Equal(ProjectApp.Unity, old.App);
        var json = JsonSerializer.Serialize(new ProjectEntry { Name = "Film", UnityPath = "D:/Film", App = ProjectApp.Resolve }, Json.Options);
        Assert.Contains("\"App\":\"Resolve\"", json);
        Assert.DoesNotContain("AppName", json);
        Assert.Equal(ProjectApp.Resolve, JsonSerializer.Deserialize<ProjectEntry>(json, Json.Options)!.App);
    }

    [Fact]
    public void Catalogue_lists_a_whole_pack_link_with_its_pack_and_licence()
    {
        var (paths, cat, _) = Setup();
        var proj = MakeProject(ProjectApp.Godot);
        var m = ProjectSync.Load(proj);
        var pack = Pack(cat, "Cars");
        pack.Licence = "CC0";
        ProjectSync.LinkPack(proj, m, paths, cat, pack, app: ProjectApp.Godot);
        var files = CatalogueTargets.ProjectFiles(new ProjectEntry { Name = "G", UnityPath = proj, App = ProjectApp.Godot }, m, _ => cat);
        Assert.Contains("WholePack", files["assets.csv"]);
        Assert.Contains("CC0", files["assets.csv"]);
        var (sent, _) = ProjectAvailability.SentIds(m, Lib, proj);
        Assert.Contains(cat.Assets.Single(a => a.Name == "Car.obj").Id, sent);
        Assert.DoesNotContain("", sent);
    }
}
