using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;

public class ListSortingTests
{
    private static AssetRecord F(string path, string? inner = null, AssetKind kind = AssetKind.Model, long size = 1) => new()
    {
        Id = path + (inner == null ? "" : "!" + inner), Path = path, InnerPath = inner,
        Name = Path.GetFileName(inner ?? path), Kind = kind, Size = size,
    };

    [Fact]
    public void NamesSortAToZWithNumbersInOrder()
    {
        var items = new[] { F("b/Crate10.fbx"), F("a/crate2.fbx"), F("Anchor.fbx") };
        Assert.Equal(new[] { "Anchor.fbx", "crate2.fbx", "Crate10.fbx" }, ListSorting.Sort(items, FileSort.NameAToZ).Select(a => a.Name));
        Assert.Equal("Crate10.fbx", ListSorting.Sort(items, FileSort.NameZToA).First().Name);
        Assert.Equal(FileSort.NameAToZ, ListSorting.Parse("nonsense"));
        Assert.Equal(FileSort.Largest, ListSorting.Parse("Size (largest first)"));
    }

    private static readonly AssetRecord Pkg = F("Pirate.unitypackage", kind: AssetKind.UnityPackage);
    private static readonly AssetRecord[] Inside = { F("Pirate.unitypackage", "Assets/zeta.fbx"), F("Pirate.unitypackage", "Assets/alpha.fbx") };

    [Fact]
    public void PackagesStayClosedUntilOpened()
    {
        var matches = new[] { Pkg, F("ship.fbx") }.Concat(Inside);
        var closed = PackageTree.Build(matches, FileSort.NameAToZ, null, _ => Pkg, _ => null, filtering: false);
        Assert.Equal(new[] { "Pirate.unitypackage", "ship.fbx" }, closed.Select(r => r.Record.Name));
        Assert.Equal(2, closed[0].Inside);
        Assert.False(closed[0].Open);

        var open = PackageTree.Build(matches, FileSort.NameAToZ, null, _ => Pkg, p => p == Pkg.Path ? true : null, filtering: false);
        Assert.Equal(new[] { "Pirate.unitypackage", "alpha.fbx", "zeta.fbx", "ship.fbx" }, open.Select(r => r.Record.Name));
        Assert.Equal(new[] { 0, 1, 1, 0 }, open.Select(r => r.Depth));
    }

    [Fact]
    public void SearchOpensThePackageAndShowsOnlyMatches()
    {
        // The package's name doesn't match "alpha", but a file inside it does.
        var rows = PackageTree.Build(new[] { Inside[1] }, FileSort.NameAToZ, null, _ => Pkg, _ => null, filtering: true);
        Assert.Equal(new[] { "Pirate.unitypackage", "alpha.fbx" }, rows.Select(r => r.Record.Name));
        Assert.True(rows[0].Open);
        // Closing it while searching keeps it closed.
        var shut = PackageTree.Build(new[] { Inside[1] }, FileSort.NameAToZ, null, _ => Pkg, _ => false, filtering: true);
        Assert.Single(shut);
    }

    [Fact]
    public void SamePackagePathInTwoLibrariesStaysApart()
    {
        var pkgA = F("Pirate.unitypackage", kind: AssetKind.UnityPackage);
        var pkgB = F("Pirate.unitypackage", kind: AssetKind.UnityPackage);
        var inA = F("Pirate.unitypackage", "Assets/a.fbx");
        var inB = F("Pirate.unitypackage", "Assets/b.fbx");
        var lib = new Dictionary<AssetRecord, string>(ReferenceEqualityComparer.Instance) { [pkgA] = "A", [inA] = "A", [pkgB] = "B", [inB] = "B" };
        string Key(AssetRecord a) => lib[a] + "|" + a.Path;
        var rows = PackageTree.Build(new[] { pkgA, pkgB, inA, inB }, FileSort.NameAToZ, null,
            k => k.StartsWith("A") ? pkgA : pkgB, _ => true, filtering: false, keyOf: Key);
        Assert.Equal(4, rows.Count);
        var a = rows.FindIndex(r => ReferenceEquals(r.Record, pkgA));
        var b = rows.FindIndex(r => ReferenceEquals(r.Record, pkgB));
        Assert.Same(inA, rows[a + 1].Record);
        Assert.Same(inB, rows[b + 1].Record);
        Assert.Equal(1, rows[a].Inside);
    }
}
