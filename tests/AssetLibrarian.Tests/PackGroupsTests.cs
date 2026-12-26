using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;

public class PackGroupsTests
{
    private static PackageRow R(string pack, string name, long size = 1, int inside = 0, bool open = false) =>
        new(new AssetRecord { Id = pack + "/" + name, Path = pack + "/" + name, Name = name, PackKey = pack, Size = size }, 0, inside, open);

    private static List<PackGroup> Build(PackageRow[] rows, FileSort sort = FileSort.NameAToZ, Func<string, bool?>? choice = null, int cap = 100) =>
        PackGroups.Build(rows, sort, a => a.PackKey, a => a.PackKey, choice ?? (_ => null), cap);

    [Fact]
    public void FilesGoUnderTheirPackAndPacksStartOpen()
    {
        var g = Build(new[] { R("Pirate", "anchor.fbx"), R("City", "bench.fbx"), R("Pirate", "ship.fbx") });
        Assert.Equal(new[] { "City", "Pirate" }, g.Select(x => x.Key));
        Assert.Equal(new[] { "anchor.fbx", "ship.fbx" }, g[1].Files.Select(f => f.Record.Name));
        Assert.All(g, x => Assert.True(x.Open));
    }

    [Fact]
    public void ACollapsedPackKeepsItsHeadingAndFiles()
    {
        var g = Build(new[] { R("City", "bench.fbx"), R("Pirate", "ship.fbx") }, choice: k => k == "City" ? false : null);
        Assert.False(g[0].Open);
        Assert.False(g[0].HeldBack);
        Assert.Single(g[0].Files);
        Assert.True(g[1].Open);
    }

    [Fact]
    public void PacksFollowTheSort()
    {
        // Rows arrive sorted: by size here, so the pack with the largest file leads.
        var bySize = new[] { R("Pirate", "ship.fbx", 9), R("City", "bench.fbx", 5), R("Pirate", "anchor.fbx", 1) };
        Assert.Equal(new[] { "Pirate", "City" }, Build(bySize, FileSort.Largest).Select(x => x.Key));
        Assert.Equal(new[] { "Pack 2", "Pack 10" }, Build(new[] { R("Pack 10", "a"), R("Pack 2", "b") }).Select(x => x.Key));
        Assert.Equal(new[] { "Pack 10", "Pack 2" }, Build(new[] { R("Pack 2", "b"), R("Pack 10", "a") }, FileSort.NameZToA).Select(x => x.Key));
    }

    [Fact]
    public void ALongListStillListsEveryPack()
    {
        var rows = new[] { R("A", "1"), R("A", "2"), R("B", "p.zip", inside: 5, open: true), R("C", "3") };
        var g = Build(rows, cap: 3);
        Assert.Equal(new[] { true, false, true }, g.Select(x => x.Open)); // B's opened package makes it too long
        Assert.True(g[1].HeldBack);
        // Opened by hand: open whatever the length, and the others give way.
        var picked = Build(rows, choice: k => k == "B" ? true : null, cap: 3);
        Assert.Equal(new[] { false, true, false }, picked.Select(x => x.Open));
        // A pack that is the whole list is always open.
        Assert.True(Build(new[] { R("A", "1"), R("A", "2") }, cap: 1)[0].Open);
    }

    [Fact]
    public void CollapsedPacksAreRemembered()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var s = new AppSettings();
            s.CollapsedPacks.Add("D:/Lib|3D/Synty/Pirate");
            s.Save(file);
            Assert.Contains("d:/lib|3d/synty/pirate", AppSettings.Load(file).CollapsedPacks);
        }
        finally { File.Delete(file); }
    }
}
