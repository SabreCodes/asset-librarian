using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using AssetLibrarian.Core.Scanning;

namespace AssetLibrarian.Tests;

public class LibraryDeleteTests : IDisposable
{
    private readonly string _lib = Path.Combine(Path.GetTempPath(), "al-del-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_lib, true); } catch (IOException) { } }

    private (LibraryPaths, Catalogue, GroupIndex) Setup()
    {
        var pack = Path.Combine(_lib, "3D", "Kenney", "Cars");
        Directory.CreateDirectory(Path.Combine(pack, "Models"));
        Directory.CreateDirectory(Path.Combine(pack, "Textures"));
        File.WriteAllText(Path.Combine(pack, "Models", "Car.obj"), "mtllib Car.mtl\nv 0 0 0\n");
        File.WriteAllText(Path.Combine(pack, "Models", "Car.mtl"), "newmtl a\nmap_Kd ../Textures/Paint.png\nmap_Bump ../Textures/CarOnly_N.png\n");
        File.WriteAllText(Path.Combine(pack, "Models", "Van.obj"), "mtllib Van.mtl\nv 0 0 0\n");
        File.WriteAllText(Path.Combine(pack, "Models", "Van.mtl"), "newmtl a\nmap_Kd ../Textures/Paint.png\n");
        File.WriteAllBytes(Path.Combine(pack, "Textures", "Paint.png"), new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(pack, "Textures", "CarOnly_N.png"), new byte[] { 0x89, 0x50, 0x4E, 0x47, 4, 5, 6 });
        var cat = new Scanner(_lib).Scan(null);
        return (new LibraryPaths(_lib), cat, new GroupIndex(cat, new RelationFinder(cat)));
    }

    [Fact]
    public void Deleting_a_model_takes_its_own_files_but_keeps_shared_textures()
    {
        var (paths, cat, groups) = Setup();
        var car = cat.Assets.Single(a => a.Name == "Car.obj");
        var plan = LibraryDelete.PlanAssets(new[] { car }, cat, groups);
        Assert.Contains(plan.Files, f => f.EndsWith("Car.obj"));
        Assert.Contains(plan.Files, f => f.EndsWith("Car.mtl"));
        Assert.Contains(plan.Files, f => f.EndsWith("CarOnly_N.png"));
        Assert.DoesNotContain(plan.Files, f => f.EndsWith("Paint.png")); // the van uses it too
        Assert.Contains(plan.KeptShared, f => f.EndsWith("Paint.png"));
    }

    [Fact]
    public void Delete_moves_to_ToDelete_then_put_back_or_delete_permanently()
    {
        var (paths, cat, groups) = Setup();
        var car = cat.Assets.Single(a => a.Name == "Car.obj");
        var plan = LibraryDelete.PlanAssets(new[] { car }, cat, groups);
        var (moved, fails, batch) = LibraryDelete.Move(plan, cat, paths, new DateTime(2026, 12, 6, 9, 30, 0));
        Assert.Empty(fails);
        Assert.Equal(plan.Files.Count, moved);
        Assert.False(File.Exists(paths.Full("3D/Kenney/Cars/Models/Car.obj")));
        Assert.True(File.Exists(paths.Full("_ToDelete/Deleted 2026-12-06 09-30-00/3D/Kenney/Cars/Models/Car.obj")));
        Assert.True(File.Exists(paths.Full("3D/Kenney/Cars/Textures/Paint.png")));

        var bin = Assert.Single(LibraryDelete.Bins(paths));
        Assert.Equal(moved, bin.Files);

        // Put back
        Assert.Empty(new FileOps(paths).Undo(batch, cat));
        Assert.True(File.Exists(paths.Full("3D/Kenney/Cars/Models/Car.obj")));
        Assert.Empty(LibraryDelete.Bins(paths));

        // Delete again, then for good
        var plan2 = LibraryDelete.PlanAssets(new[] { cat.Assets.Single(a => a.Name == "Car.obj") }, cat, groups);
        var (_, _, batch2) = LibraryDelete.Move(plan2, cat, paths, new DateTime(2026, 12, 6, 9, 31, 0));
        int gone = LibraryDelete.PurgeBatch(paths, batch2, cat);
        Assert.Equal(plan2.Files.Count, gone);
        Assert.False(Directory.Exists(paths.Full("_ToDelete/Deleted 2026-12-06 09-31-00")));
        Assert.Empty(LibraryDelete.Bins(paths));
        Assert.DoesNotContain(new FileOps(paths).UndoableBatches(), b => b.Batch == batch2);
        Assert.True(File.Exists(paths.Full("3D/Kenney/Cars/Models/Van.obj"))); // nothing else touched
        Assert.True(File.Exists(paths.Full("3D/Kenney/Cars/Textures/Paint.png")));
    }

    [Fact]
    public void Deleting_an_asset_takes_its_joined_shapes()
    {
        var (paths, cat, groups) = Setup();
        var car = cat.Assets.Single(a => a.Name == "Car.obj"); var van = cat.Assets.Single(a => a.Name == "Van.obj");
        GroupEdit.JoinShapes(cat, groups, car, new[] { van });
        groups = new GroupIndex(cat, new RelationFinder(cat));
        var plan = LibraryDelete.PlanAssets(new[] { car }, cat, groups);
        Assert.Contains(plan.Files, f => f.EndsWith("Van.obj"));
        Assert.Contains(plan.Files, f => f.EndsWith("Paint.png")); // nobody else uses it now
    }

    [Fact]
    public void Deleting_a_pack_takes_all_its_files()
    {
        var (paths, cat, _) = Setup();
        var pack = cat.Packs.Single(p => p.Name.Contains("Cars"));
        var plan = LibraryDelete.PlanPack(pack, cat);
        Assert.Equal(6, plan.Files.Count);
    }

    [Fact]
    public void Purge_only_touches_ToDelete()
    {
        var (paths, _, _) = Setup();
        Assert.Throws<InvalidOperationException>(() => LibraryDelete.PurgeFolder(paths, paths.Full("3D")));
        Assert.Throws<InvalidOperationException>(() => LibraryDelete.PurgeFolder(paths, paths.ToDeleteDir));
    }
}
