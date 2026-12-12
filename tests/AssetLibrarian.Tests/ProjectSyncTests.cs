using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using AssetLibrarian.Core.Projects;
using AssetLibrarian.Core.Scanning;

namespace AssetLibrarian.Tests;

public class ProjectSyncTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "al-psync-" + Guid.NewGuid().ToString("N"));
    private string Lib => Path.Combine(_tmp, "lib");
    private string Proj => Path.Combine(_tmp, "Game");
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch (IOException) { } }

    private (LibraryPaths, Catalogue, RelationFinder) Setup()
    {
        var pack = Path.Combine(Lib, "3D", "Kenney", "Cars");
        Directory.CreateDirectory(Path.Combine(pack, "Models"));
        Directory.CreateDirectory(Path.Combine(pack, "Textures"));
        File.WriteAllText(Path.Combine(pack, "Models", "Car.obj"), "mtllib Car.mtl\nv 0 0 0\n");
        File.WriteAllText(Path.Combine(pack, "Models", "Car.mtl"), "newmtl a\nmap_Kd ../Textures/Paint.png\n");
        File.WriteAllText(Path.Combine(pack, "Models", "Van.obj"), "mtllib Van.mtl\nv 0 0 0\n");
        File.WriteAllText(Path.Combine(pack, "Models", "Van.mtl"), "newmtl a\nmap_Kd ../Textures/Paint.png\n");
        File.WriteAllBytes(Path.Combine(pack, "Textures", "Paint.png"), new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 });
        Directory.CreateDirectory(Path.Combine(Proj, "Assets"));
        Directory.CreateDirectory(Path.Combine(Proj, "ProjectSettings"));
        var cat = new Scanner(Lib).Scan(null);
        return (new LibraryPaths(Lib), cat, new RelationFinder(cat));
    }

    private static AssetRecord Get(Catalogue c, string name) => c.Assets.Single(a => a.Name == name);

    [Fact]
    public void Putting_back_with_nothing_sent_writes_nothing_into_the_project()
    {
        var (paths, cat, rel) = Setup();
        var before = Directory.EnumerateFileSystemEntries(Proj, "*", SearchOption.AllDirectories).ToList();
        var r = ProjectSync.Sync(Proj, ProjectSync.Load(Proj), lib => (paths, cat), (a, _, c) => ProjectSync.Needs(a, c, rel));
        Assert.Equal(0, r.Written);
        Assert.False(File.Exists(ProjectSync.ManifestPath(Proj)));
        Assert.Equal(before, Directory.EnumerateFileSystemEntries(Proj, "*", SearchOption.AllDirectories).ToList());
    }

    [Fact]
    public void Link_copies_needed_files_and_records_them()
    {
        var (paths, cat, rel) = Setup();
        var m = ProjectSync.Load(Proj);
        var r = ProjectSync.Link(Proj, m, paths, cat, new[] { Get(cat, "Car.obj") }, a => ProjectSync.Needs(a, cat, rel));
        Assert.Empty(r.Problems);
        var link = Assert.Single(ProjectSync.Load(Proj).Links);
        Assert.Contains(link.Copies, c => c.Rel.EndsWith("/Car.obj"));
        Assert.Contains(link.Copies, c => c.Rel.EndsWith("/Paint.png"));
        foreach (var c in link.Copies) Assert.True(File.Exists(Path.Combine(Proj, c.Rel)), c.Rel);
        Assert.Equal(LinkState.InUnity, ProjectSync.Status(Proj, link, true).State);
    }

    [Fact]
    public void Remove_keeps_shared_and_edited_files_and_put_back_restores()
    {
        var (paths, cat, rel) = Setup();
        var m = ProjectSync.Load(Proj);
        ProjectSync.Link(Proj, m, paths, cat, new[] { Get(cat, "Car.obj"), Get(cat, "Van.obj") }, a => ProjectSync.Needs(a, cat, rel));
        // A file of the user's own in the same folder is never touched.
        var carRel = m.Links[0].Copies.First(c => c.Rel.EndsWith("/Car.obj")).Rel;
        var own = Path.Combine(Proj, Path.GetDirectoryName(carRel)!, "Mine.txt");
        File.WriteAllText(own, "mine");
        // The user edited Car.mtl inside Unity.
        var mtl = m.Links[0].Copies.First(c => c.Rel.EndsWith("/Car.mtl")).Rel;
        File.AppendAllText(Path.Combine(Proj, mtl), "# tweaked\n");

        var car = m.Links.Single(l => l.Name == "Car.obj");
        var plan = ProjectSync.PlanRemoval(Proj, m, new[] { car });
        Assert.Contains(plan.Shared, s => s.EndsWith("/Paint.png"));   // Van still uses it
        Assert.Contains(plan.Edited, s => s.EndsWith("/Car.mtl"));
        Assert.Contains(plan.ToMove, s => s.EndsWith("/Car.obj"));

        var (moved, batch, problems) = ProjectSync.Remove(Proj, m, plan, paths);
        Assert.Empty(problems);
        Assert.Equal(1, moved);
        Assert.False(File.Exists(Path.Combine(Proj, carRel)));
        Assert.True(File.Exists(Path.Combine(batch, carRel)));                      // moved, not deleted
        Assert.True(File.Exists(own));
        Assert.True(File.Exists(Path.Combine(Proj, mtl)));
        Assert.Single(ProjectSync.Load(Proj).Links);
        Assert.Contains(batch, ProjectSync.RemovalBatches(paths));

        var (restored, p2) = ProjectSync.PutBack(batch);
        Assert.Empty(p2);
        Assert.Equal(1, restored);
        Assert.True(File.Exists(Path.Combine(Proj, carRel)));
        Assert.Equal(2, ProjectSync.Load(Proj).Links.Count);
    }

    [Fact]
    public void Removing_everything_clears_empty_folders_and_sync_puts_missing_back()
    {
        var (paths, cat, rel) = Setup();
        var m = ProjectSync.Load(Proj);
        ProjectSync.Link(Proj, m, paths, cat, new[] { Get(cat, "Car.obj") }, a => ProjectSync.Needs(a, cat, rel));
        var png = m.Links[0].Copies.First(c => c.Rel.EndsWith("/Paint.png")).Rel;
        File.Move(Path.Combine(Proj, png), Path.Combine(_tmp, "gone.png"));
        Assert.Equal(LinkState.MissingInUnity, ProjectSync.Status(Proj, m.Links[0], true).State);

        var r = ProjectSync.Sync(Proj, m, lib => AppSettings.SamePath(lib, Lib) ? (paths, cat) : null, (a, _, c) => ProjectSync.Needs(a, c, rel));
        Assert.Equal(1, r.Written);
        Assert.True(File.Exists(Path.Combine(Proj, png)));

        ProjectSync.Remove(Proj, m, ProjectSync.PlanRemoval(Proj, m, m.Links.ToList()), paths);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(Proj, "Assets")));
    }

    [Fact]
    public void Status_spots_an_edit_that_keeps_the_same_size()
    {
        var (paths, cat, rel) = Setup();
        var m = ProjectSync.Load(Proj);
        ProjectSync.Link(Proj, m, paths, cat, new[] { Get(cat, "Car.obj") }, a => ProjectSync.Needs(a, cat, rel));
        var obj = Path.Combine(Proj, m.Links[0].Copies.First(c => c.Rel.EndsWith("/Car.obj")).Rel);
        var text = File.ReadAllText(obj);
        File.WriteAllText(obj, text.Replace("v 0 0 0", "v 1 0 0"));   // same length, different content
        File.SetLastWriteTimeUtc(obj, DateTime.UtcNow.AddMinutes(1));
        Assert.Equal(LinkState.ChangedInUnity, ProjectSync.Status(Proj, m.Links[0], true).State);
    }

    [Fact]
    public void Colour_sheet_model_asks_Unity_for_one_material_per_ticked_colour_and_removal_takes_them()
    {
        var (paths, cat, rel) = Setup();
        var car = Get(cat, "Car.obj");
        var groups = new GroupIndex(cat, rel);
        var g = groups.GroupFor(car.Id)!;
        g.Colours = new() { new AtlasColour { Name = "Colour 1", U = 0, V = 0.75 }, new AtlasColour { Name = "Colour 2", U = 0.25, V = 0.75 }, new AtlasColour { Name = "Colour 3", U = 0.5, V = 0.75 } };
        var m = ProjectSync.Load(Proj);
        ProjectSync.Link(Proj, m, paths, cat, new[] { car }, a => ProjectSync.Needs(a, cat, rel, groups));
        var link = m.Links.Single();
        link.Colours = new() { "Colour 1", "Colour 3" };
        Assert.Equal(2, ProjectSync.QueueColourMaterials(Proj, m, link, g, cat));
        var mats = link.Copies.Where(c => c.Size == ProjectSync.MadeInUnity).Select(c => c.Rel).ToList();
        Assert.Equal(2, mats.Count);
        Assert.All(mats, r => Assert.Matches(@"/Materials/Car - Colour [13]\.mat$", r));
        Assert.DoesNotContain("/Models/", mats[0]);
        // The request for the Unity add-on.
        var req = Directory.GetFiles(Core.Export.UnityExporter.InboxDir(Proj), "*.json").Select(File.ReadAllText).Single(t => t.Contains("\"materials\""));
        Assert.Contains("Paint.png", req);
        Assert.Contains("0.5", req);
        // Before Unity has made them they don't count as missing.
        Assert.Equal(LinkState.InUnity, ProjectSync.Status(Proj, link, true).State);
        // Unity made one; removing the asset takes it along (to _ToDelete).
        var made = Path.Combine(Proj, mats[0]);
        Directory.CreateDirectory(Path.GetDirectoryName(made)!);
        File.WriteAllText(made, "%YAML material");
        var plan = ProjectSync.PlanRemoval(Proj, m, new[] { link });
        Assert.Contains(mats[0], plan.ToMove);
    }

    [Fact]
    public void A_normal_map_found_by_its_look_at_import_goes_into_the_materials()
    {
        var (paths, cat, rel) = Setup();
        File.WriteAllBytes(Path.Combine(Lib, "3D", "Kenney", "Cars", "Textures", "Detail.png"), new byte[] { 0x89, 0x50, 0x4E, 0x47, 9 });
        cat = new Scanner(Lib).Scan(null); rel = new RelationFinder(cat);
        var car = Get(cat, "Car.obj"); var detail = Get(cat, "Detail.png");
        var groups = new GroupIndex(cat, rel);
        var g = groups.GroupFor(car.Id)!;
        g.RelatedIds.Add(detail.Id);
        g.MapKinds = new() { [detail.Id] = "Normal" };
        g.Colours = new() { new AtlasColour { Name = "Colour 1" }, new AtlasColour { Name = "Colour 2", U = 0.5 } };
        var m = ProjectSync.Load(Proj);
        ProjectSync.Link(Proj, m, paths, cat, new[] { car }, a => ProjectSync.Needs(a, cat, rel, groups));
        Assert.Equal(2, ProjectSync.QueueColourMaterials(Proj, m, m.Links[0], g, cat));
        var req = Directory.GetFiles(Core.Export.UnityExporter.InboxDir(Proj), "*.json").Select(File.ReadAllText).Single(t => t.Contains("\"materials\""));
        Assert.Matches("\"Texture\": \"[^\"]*Paint.png\"", req);
        Assert.Matches("\"NormalMap\": \"[^\"]*Detail.png\"", req);
    }
}
