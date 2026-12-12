using System.Text.Json;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Projects;
using AssetLibrarian.Core.Sync;

namespace AssetLibrarian.Tests;

public class ProjectAvailabilityTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "al-avail-" + Guid.NewGuid().ToString("N"));
    private string Lib => Path.Combine(_tmp, "Main");
    private string Proj => Path.Combine(_tmp, "Game");
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch (IOException) { } }

    private Catalogue Cat()
    {
        Directory.CreateDirectory(Lib);
        Directory.CreateDirectory(Path.Combine(Proj, "Assets"));
        Directory.CreateDirectory(Path.Combine(Proj, "ProjectSettings"));
        var cat = new Catalogue { LibraryRoot = Lib };
        cat.Packs.Add(new PackInfo { Key = "3D/Kenney/Cars", Name = "Cars", Vendor = "Kenney", Licence = "CC0" });
        cat.Packs.Add(new PackInfo { Key = "3D/Kenney/Trees", Name = "Trees", Vendor = "Kenney", Licence = "CC0" });
        cat.Packs.Add(new PackInfo { Key = "3D/Someone/Castle", Name = "Castle", Vendor = "Someone", Licence = "CC BY-NC 4.0" });
        cat.Packs.Add(new PackInfo { Key = "Audio/Mystery/Bleeps", Name = "Bleeps", Vendor = "Mystery", Licence = "Unknown" });
        void A(string id, string pack, string path) => cat.Assets.Add(new AssetRecord { Id = id, PackKey = pack, Path = path, Name = Path.GetFileName(path), Kind = AssetKind.Model, Extension = ".fbx" });
        A("car", "3D/Kenney/Cars", "3D/Kenney/Cars/Models/Car.fbx");
        A("van", "3D/Kenney/Cars", "3D/Kenney/Cars/Models/Van.fbx");
        A("paint", "3D/Kenney/Cars", "3D/Kenney/Cars/Textures/Paint.png");
        A("oak", "3D/Kenney/Trees", "3D/Kenney/Trees/Models/Oak.fbx");
        A("tower", "3D/Someone/Castle", "3D/Someone/Castle/Tower.fbx");
        A("bleep", "Audio/Mystery/Bleeps", "Audio/Mystery/Bleeps/bleep.wav");
        return cat;
    }

    private ProjectManifest SentCar() => new()
    {
        Links = { new ProjectLink { Library = Lib, AssetId = "car", Name = "Car.fbx",
            Copies = { new ProjectCopy { Rel = "Assets/ThirdParty/Kenney/Cars/Car.fbx", SourceId = "car" },
                       new ProjectCopy { Rel = "Assets/ThirdParty/Kenney/Cars/Paint.png", SourceId = "paint" } } } },
    };

    [Fact]
    public void Picks_cover_a_whole_library_a_vendor_or_one_pack()
    {
        var cat = Cat();
        string N(string r) => "Main";
        ProjectEntry P(ProjectSource s) => new() { Name = "Game", Available = { s } };
        Assert.Equal(4, ProjectAvailability.Packs(P(new() { Library = Lib }), _ => cat, N).Count);
        Assert.Equal(new[] { "Cars", "Trees" }, ProjectAvailability.Packs(P(new() { Library = Lib, Vendor = "kenney" }), _ => cat, N).Select(p => p.Pack.Name));
        Assert.Equal("Castle", Assert.Single(ProjectAvailability.Packs(P(new() { Library = Lib, PackKey = "3D/Someone/Castle" }), _ => cat, N)).Pack.Name);
        // Another library's picks don't pull this one's packs in.
        Assert.Empty(ProjectAvailability.Packs(P(new() { Library = Path.Combine(_tmp, "Other") }), r => AppSettings.SamePath(r, Lib) ? cat : null, N));
        // A pack covered twice (vendor and single pack) is listed once.
        var both = new ProjectEntry { Name = "Game", Available = { new() { Library = Lib, Vendor = "Kenney" }, new() { Library = Lib, PackKey = "3D/Kenney/Cars" } } };
        Assert.Equal(2, ProjectAvailability.Packs(both, _ => cat, N).Count);
    }

    [Fact]
    public void Available_list_marks_sent_and_available_and_warns_on_restricted_licences()
    {
        var cat = Cat();
        var p = new ProjectEntry { Name = "Game", UnityPath = Proj, Available = { new() { Library = Lib } } };
        var dir = Path.Combine(Proj, "Assets", "ThirdParty", "Kenney", "Cars");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "Car.fbx"), "x");
        File.WriteAllText(Path.Combine(dir, "Paint.png"), "x");
        var files = ProjectAvailability.Files(p, SentCar(), _ => cat, _ => "Main");
        var cars = files["available/files/Main__3D_Kenney_Cars.csv"];
        Assert.Contains("Car.fbx,Model,.fbx,Sent,", cars);
        Assert.Contains("Paint.png,Model,.fbx,Sent,", cars); // copied in with the car, so it's in the project too
        Assert.Contains("Van.fbx,Model,.fbx,Available,", cars);
        var packs = files["available/packs.csv"];
        Assert.Contains("CC BY-NC 4.0,\"These terms don't allow commercial use", packs);
        Assert.Contains("No licence recorded", packs);
        Assert.Contains("3D/Kenney/Cars,Cars,Kenney,CC0,,", packs); // no warning on CC0
        Assert.Contains("Castle", files["available/README.md"]);
        Assert.Contains("⚠", files["available/README.md"]);
        Assert.Contains("These terms don't allow commercial use", files["available/files/Main__3D_Someone_Castle.csv"]);
    }

    [Fact]
    public void A_copy_deleted_in_Unity_is_listed_as_missing_not_sent()
    {
        var cat = Cat();
        var p = new ProjectEntry { Name = "Game", UnityPath = Proj, Available = { new() { Library = Lib, Vendor = "Kenney" } } };
        var dir = Path.Combine(Proj, "Assets", "ThirdParty", "Kenney", "Cars");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "Car.fbx"), "x"); // Paint.png was deleted inside Unity
        var cars = ProjectAvailability.Files(p, SentCar(), _ => cat, _ => "Main")["available/files/Main__3D_Kenney_Cars.csv"];
        Assert.Contains("Car.fbx,Model,.fbx,Sent,", cars);
        Assert.Contains("Paint.png,Model,.fbx,Missing,", cars);
        var (sent, missing) = ProjectAvailability.SentIds(SentCar(), Lib, Proj);
        Assert.Equal(new[] { "car" }, sent);
        Assert.Equal(new[] { "paint" }, missing);
        // Everything gone: the linked asset itself is missing too.
        File.Delete(Path.Combine(dir, "Car.fbx"));
        Assert.Contains("Car.fbx,Model,.fbx,Missing,", ProjectAvailability.Files(p, SentCar(), _ => cat, _ => "Main")["available/files/Main__3D_Kenney_Cars.csv"]);
    }

    [Fact]
    public void Licence_file_text_can_carry_the_warning()
    {
        var cat = Cat();
        File.WriteAllText(Path.Combine(Lib, "terms.txt"), "Free for personal use only.");
        var pack = new PackInfo { Key = "x", Name = "X", Licence = "Custom", LicenceFile = "terms.txt" };
        Assert.NotNull(ProjectAvailability.Warning(Lib, pack));
        // A licence file outside the library is never read.
        File.WriteAllText(Path.Combine(_tmp, "outside.txt"), "personal use only");
        Assert.Null(ProjectAvailability.Warning(Lib, new PackInfo { Key = "y", Licence = "Custom", LicenceFile = "../outside.txt" }));
    }

    [Fact]
    public void Project_catalogue_includes_what_it_can_use_without_touching_the_project_folder()
    {
        var cat = Cat();
        var before = Directory.EnumerateFileSystemEntries(Proj, "*", SearchOption.AllDirectories).ToList();
        var p = new ProjectEntry { Name = "Jam", UnityPath = Proj, Available = { new() { Library = Lib, Vendor = "Kenney" } } };
        var m = ProjectSync.Load(Proj); // no links file yet: nothing sent
        var files = CatalogueTargets.ProjectFiles(p, m, _ => cat);
        Assert.Contains("available/packs.csv", files.Keys);
        Assert.Contains("available/README.md", files["README.md"]);
        Assert.DoesNotContain(files["available/files/Main__3D_Kenney_Cars.csv"].Split('\n').Skip(1), l => l.Contains(",Sent,"));
        // Nothing was written into the Unity project, not even the links file.
        Assert.Equal(before, Directory.EnumerateFileSystemEntries(Proj, "*", SearchOption.AllDirectories).ToList());
        Assert.False(File.Exists(ProjectSync.ManifestPath(Proj)));
        // In the master repo it lands under projects/<name>/available/.
        var s = new AppSettings { GitHubOwner = "me", GitHubRepo = "asset-catalogue" };
        var plan = CatalogueTargets.Plan(s, Array.Empty<(string, Dictionary<string, string>)>(), new[] { (p, files) });
        Assert.Contains("projects/Jam/available/packs.csv", Assert.Single(plan).Files.Keys);
    }

    [Fact]
    public void No_picks_means_no_available_list_and_picks_are_saved_with_the_settings()
    {
        var cat = Cat();
        var p = new ProjectEntry { Name = "Jam", UnityPath = Proj };
        var files = CatalogueTargets.ProjectFiles(p, new ProjectManifest(), _ => cat);
        Assert.DoesNotContain(files.Keys, k => k.StartsWith("available/"));
        p.Available.Add(new ProjectSource { Library = Lib, PackKey = "3D/Kenney/Cars", PackName = "Cars" });
        var back = JsonSerializer.Deserialize<ProjectEntry>(JsonSerializer.Serialize(p))!;
        Assert.True(back.Available.Single().SameAs(p.Available[0]));
        Assert.Equal("Pack Cars (library Main)", ProjectAvailability.Describe(back.Available[0], _ => "Main"));
    }
}
