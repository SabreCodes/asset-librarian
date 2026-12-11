using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using AssetLibrarian.Core.Preview;
using AssetLibrarian.Core.Scanning;

/// <summary>
/// The shortcuts that keep big libraries quick (pack keys worked out once per path, relations looked up by name,
/// package contents sorted on opening, quick source-name checks) must give the same answers as before.
/// </summary>
public class SpeedTests
{
    private static AssetRecord R(string path, string? inner, AssetKind kind, string pack, params string[] refs) => new()
    {
        Id = AssetRecord.MakeId(path, inner), Path = path, InnerPath = inner, Name = Path.GetFileName(inner ?? path),
        Kind = kind, PackKey = pack, ReferencedFiles = refs.Length > 0 ? refs.ToList() : null,
    };

    [Fact]
    public void ModelInAZipFindsItsTexturesInThatZipOnly()
    {
        const string pack = "3D/Kenney/Props";
        var zipA = "3D/Kenney/Props/a.zip"; var zipB = "3D/Kenney/Props/b.zip";
        var model = R(zipA, "Models/Barrel.fbx", AssetKind.Model, pack, "C:\\junk\\Barrel_Albedo.png");
        var cat = new Catalogue
        {
            Assets =
            {
                model,
                R(zipA, "Textures/Barrel_Normal.png", AssetKind.Texture, pack),
                R(zipA, "Textures/Barrel_Albedo.png", AssetKind.Texture, pack),
                R(zipA, "Materials/Barrel.mat", AssetKind.Material, pack),
                R(zipA, "Textures/Crate_Albedo.png", AssetKind.Texture, pack),
                R(zipB, "Textures/Barrel_Albedo.png", AssetKind.Texture, pack), // same name, other zip: not related
                R("3D/Kenney/Props/Barrel_Height.png", null, AssetKind.Texture, pack), // loose file: not related to a zip entry
                R(zipA, "Animations/Barrel@Roll.anim", AssetKind.Animation, pack),
                R(zipA, "Animations/Idle.anim", AssetKind.Animation, pack),
            },
        };
        var set = new RelationFinder(cat).Find(model);
        // The name stored in the model first, then the others starting with "Barrel" in the order they are in the zip.
        Assert.Equal(new[] { "Textures/Barrel_Albedo.png", "Textures/Barrel_Normal.png", "Materials/Barrel.mat", "Animations/Barrel@Roll.anim" },
            set.Required.Select(a => a.InnerPath));
        Assert.All(set.Required, a => Assert.Equal(zipA, a.Path));
        Assert.Equal(new[] { "Animations/Idle.anim" }, set.Suggested.Select(a => a.InnerPath));
    }

    [Fact]
    public void LooseModelWithNoNamedTextureGetsThePacksSmallAtlas()
    {
        const string pack = "3D/Synty/Farm";
        var model = R("3D/Synty/Farm/Models/SM_Fence.fbx", null, AssetKind.Model, pack);
        var cat = new Catalogue
        {
            Assets =
            {
                model,
                R("3D/Synty/Farm/Textures/Farm_Texture_01.png", null, AssetKind.Texture, pack),
                R("3D/Synty/Farm/Textures/Farm_Texture_02.png", null, AssetKind.Texture, pack),
                R("3D/Synty/Farm/pack.zip", "Textures/Other.png", AssetKind.Texture, pack), // inside a zip: not shared with loose files
            },
        };
        var set = new RelationFinder(cat).Find(model);
        Assert.Equal(new[] { "Farm_Texture_01.png", "Farm_Texture_02.png" }, set.Required.Select(a => a.Name));
    }

    [Fact]
    public void PackKeysAreTheSameForEveryEntryOfAPackage()
    {
        var cat = new Catalogue();
        cat.Assets.Add(R("3D/Synty/Farm/Models/SM_Fence.fbx", null, AssetKind.Model, "old"));
        cat.Assets.Add(R("Unity Packages/Synty/Farm.unitypackage", null, AssetKind.UnityPackage, "old"));
        for (int i = 0; i < 5; i++) cat.Assets.Add(R("Unity Packages/Synty/Farm.unitypackage", $"Assets/M{i}.fbx", AssetKind.Model, "old"));
        cat.Assets.Add(R("Downloads/Loose.zip", null, AssetKind.Archive, "old"));
        cat.Assets.Add(R("Downloads/Loose.zip", "a.png", AssetKind.Texture, "old"));
        cat.Packs.Add(new PackInfo { Key = "old", Name = "Old" });
        cat.RekeyPacks();
        // The package joins the Farm folder pack (same vendor and name), and so do all its entries.
        Assert.All(cat.Assets.Where(a => a.Path.StartsWith("Unity Packages/")), a => Assert.Equal("3D/Synty/Farm", a.PackKey));
        Assert.All(cat.Assets.Where(a => a.Path == "Downloads/Loose.zip"), a => Assert.Equal("Downloads/Loose.zip", a.PackKey));
        Assert.Equal(new[] { "3D/Synty/Farm", "Downloads/Loose.zip" }, cat.Packs.Select(p => p.Key).Order());
    }

    [Fact]
    public void ClosedPackagesSortTheirFilesWhenOpened()
    {
        var pkg = R("p.unitypackage", null, AssetKind.UnityPackage, "p");
        var kids = new[] { "Rock10.fbx", "rock2.fbx", "Anvil.fbx" }.Select(n => R("p.unitypackage", n, AssetKind.Model, "p")).ToList();
        var rows = PackageTree.Build(kids.Prepend(pkg), FileSort.NameAToZ, null, _ => null, _ => false, filtering: false);
        var row = Assert.Single(rows);
        Assert.Equal(3, row.Kids!.Count);
        Assert.Equal(new[] { "Anvil.fbx", "rock2.fbx", "Rock10.fbx" }, row.Kids.Select(k => k.Name));
        Assert.Equal("rock2.fbx", row.Kids[1].Name);
    }

    [Theory]
    [InlineData("Rock_2", "Rock_10", -1)]
    [InlineData("Rock_01", "Rock_1", 1)] // "01" after "1"
    [InlineData("Rock_007", "Rock_7", 1)]
    [InlineData("rock_3", "Rock_3", 1)] // same apart from case: a fixed order
    [InlineData("Plank", "Plank", 0)]
    [InlineData("A99999999999999999999", "A100000000000000000000", -1)] // longer than a long: still number order
    public void NaturalOrderComparesNumbersAsNumbers(string a, string b, int sign)
    {
        Assert.Equal(sign, Math.Sign(NaturalOrder.Instance.Compare(a, b)));
        Assert.Equal(-sign, Math.Sign(NaturalOrder.Instance.Compare(b, a)));
    }

    [Theory]
    [InlineData("SourceFiles", true)]
    [InlineData("POLYGON_Generic_SourceFiles_v3", true)]
    [InlineData("Source Files", true)]
    [InlineData("ResourceFiles", false)]
    [InlineData("Textures", false)]
    public void SourceFileNamesStillMatch(string name, bool expected) => Assert.Equal(expected, SourceFiles.IsSourceFilesName(name));

    [Theory]
    [InlineData("_Source", true)]
    [InlineData("Sources", true)]
    [InlineData("Resources", false)]
    [InlineData("Models", false)]
    public void SourceFolderNamesStillMatch(string name, bool expected) => Assert.Equal(expected, SourceFiles.IsSourceFolderName(name));
}
