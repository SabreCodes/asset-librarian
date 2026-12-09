using System.IO.Compression;
using System.Text;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using AssetLibrarian.Core.Preview;
using AssetLibrarian.Core.Scanning;
using Xunit;

namespace AssetLibrarian.Tests;

/// <summary>Fixes from the Dec 2026 batch: rigged FBX previews, one pack per import, archive browsing.</summary>
public class PreviewFixesTests
{
    // ---- Binary FBX writer, just enough for node trees (7.5 layout: 64-bit headers). ----
    private sealed record Node(string Name, int? IntProp, params Node[] Kids);

    private static byte[] Fbx(uint version, params Node[] top)
    {
        bool wide = version >= 7500;
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write(Encoding.ASCII.GetBytes("Kaydara FBX Binary  \0"));
        w.Write((byte)0x1A); w.Write((byte)0);
        w.Write(version);
        void Header(long end, long props, long propLen) { if (wide) { w.Write((ulong)end); w.Write((ulong)props); w.Write((ulong)propLen); } else { w.Write((uint)end); w.Write((uint)props); w.Write((uint)propLen); } }
        void Null() => w.Write(new byte[wide ? 25 : 13]);
        void Write(Node n)
        {
            long start = ms.Position;
            Header(0, n.IntProp == null ? 0 : 1, n.IntProp == null ? 0 : 5);
            w.Write((byte)n.Name.Length); w.Write(Encoding.ASCII.GetBytes(n.Name));
            if (n.IntProp is { } v) { w.Write((byte)'I'); w.Write(v); }
            foreach (var k in n.Kids) Write(k);
            if (n.Kids.Length > 0) Null();
            long end = ms.Position;
            ms.Position = start; Header(end, n.IntProp == null ? 0 : 1, n.IntProp == null ? 0 : 5); ms.Position = end;
        }
        foreach (var n in top) Write(n);
        Null();
        return ms.ToArray();
    }

    [Theory]
    [InlineData(7400u)]
    [InlineData(7500u)]
    public void Fbx_patch_hides_only_the_second_and_later_uv_sets(uint version)
    {
        var data = Fbx(version,
            new Node("Objects", null,
                new Node("Geometry", null,
                    new Node("LayerElementUV", 0, new Node("MappingInformationType", null)),
                    new Node("LayerElementUV", 1, new Node("MappingInformationType", null)),
                    new Node("LayerElementUV", 2))));
        Assert.Equal(2, FbxPatch.HideExtraUvSets(data));
        var text = Encoding.ASCII.GetString(data);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, "LayerElementUV"));
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(text, "LayerElementUX").Count);
        Assert.Equal(0, FbxPatch.HideExtraUvSets(Encoding.ASCII.GetBytes("; FBX 7.4.0 project file (ASCII)")));
    }

    // ---- One pack per import ----
    private static AssetRecord A(string path, string? inner = null) => new()
    {
        Id = AssetRecord.MakeId(path, inner), Path = path, InnerPath = inner, Name = Path.GetFileName(inner ?? path),
        Kind = Classifier.Classify(inner ?? path), PackKey = PackDetector.PackKeyFor(path),
    };

    [Fact]
    public void Source_zip_inside_a_pack_folder_belongs_to_that_pack()
    {
        Assert.Equal("3D/Synty/POLYGON - Holiday 2025",
            PackDetector.PackKeyFor("3D/Synty/POLYGON - Holiday 2025/_Source/POLYGON_Holiday_2025_SourceFiles_v2.zip"));
        // A zip somewhere else is still its own pack.
        Assert.Equal("~ TO SORT ~/Thing.zip", PackDetector.PackKeyFor("~ TO SORT ~/Thing.zip"));
    }

    [Fact]
    public void Unity_package_joins_its_folder_pack_by_import_record_or_by_name()
    {
        var assets = new List<AssetRecord>
        {
            A("3D/Synty/POLYGON - Santa Pack/POLYGON_SantaCharacter_ICON.png"),
            A("Unity Packages/Synty/POLYGON_Santa_Unity_2022_3_v1_2_1.unitypackage"),
            A("Unity Packages/Synty/POLYGON_Santa_Unity_2022_3_v1_2_1.unitypackage", "Assets/Synty/PolygonSanta/Models/Character_Santa.fbx"),
            A("3D/Synty/POLYGON - Holiday 2025/POLYGON_Holiday_2025_ICON.png"),
            A("Unity Packages/Synty/POLYGON_Holiday_2025_Unity_2022_3_v1_1_1_URP.unitypackage"),
            A("Unity Packages/Synty/POLYGON_Generic_Unity_2022_3_v1_0.unitypackage"), // no folder: stays on its own
            A("Unity Packages/Kenney/POLYGON_Holiday_2025.unitypackage"),                // other vendor: no match
        };
        // Holiday has an import record; Santa only matches by name ("Pack" and the Unity/version tags ignored).
        var imported = new[]
        {
            new ImportedPack { Files = { "3D/Synty/POLYGON - Holiday 2025/POLYGON_Holiday_2025_ICON.png", "Unity Packages/Synty/POLYGON_Holiday_2025_Unity_2022_3_v1_1_1_URP.unitypackage" } },
        };
        PackDetector.JoinPacks(assets, imported);
        Assert.Equal("3D/Synty/POLYGON - Santa Pack", assets[1].PackKey);
        Assert.Equal("3D/Synty/POLYGON - Santa Pack", assets[2].PackKey);
        Assert.Equal("3D/Synty/POLYGON - Holiday 2025", assets[4].PackKey);
        Assert.Equal(assets[5].Path, assets[5].PackKey);
        Assert.Equal(assets[6].Path, assets[6].PackKey);
    }

    [Fact]
    public void Rekey_merges_three_cards_into_one_pack()
    {
        var cat = new Catalogue
        {
            Assets =
            {
                A("3D/Synty/POLYGON - Holiday 2025/POLYGON_Holiday_2025_ICON.png"),
                A("3D/Synty/POLYGON - Holiday 2025/_Source/POLYGON_Holiday_2025_SourceFiles_v2.zip"),
                A("3D/Synty/POLYGON - Holiday 2025/_Source/POLYGON_Holiday_2025_SourceFiles_v2.zip", "Source_Files/FBX/SM_Prop_Gift_01.fbx"),
                A("Unity Packages/Synty/POLYGON_Holiday_2025_Unity_2022_3_v1_1_1_URP.unitypackage"),
            },
        };
        // Keys as an older version saved them: the zip and the package were packs of their own.
        cat.Assets[1].PackKey = cat.Assets[2].PackKey = cat.Assets[1].Path;
        cat.Assets[3].PackKey = cat.Assets[3].Path;
        cat.Packs = cat.Assets.Select(a => a.PackKey).Distinct().Select(k => new PackInfo { Key = k, Name = PackDetector.NiceName(k), Vendor = "Synty" }).ToList();
        cat.RekeyPacks();
        var pack = Assert.Single(cat.Packs);
        Assert.Equal("3D/Synty/POLYGON - Holiday 2025", pack.Key);
    }

    [Fact]
    public void Kept_archive_only_joins_a_folder_of_the_vendor_its_name_gives()
    {
        var assets = new List<AssetRecord>
        {
            A("3D/Synty/Starter/Icon.png"),
            A("_Archives/Kenney - Starter.zip"),
            A("_Archives/Starter.zip"),
        };
        PackDetector.JoinPacks(assets, null);
        Assert.Equal("_Archives/Kenney - Starter.zip", assets[1].PackKey);
        Assert.Equal("3D/Synty/Starter", assets[2].PackKey);
    }

    [Fact]
    public void Rekey_keeps_the_hand_edited_details_when_packs_merge()
    {
        var cat = new Catalogue
        {
            Assets = { A("3D/Synty/Town/Icon.png"), A("Unity Packages/Synty/Town_Unity_2022_3.unitypackage") },
        };
        cat.Assets[1].PackKey = cat.Assets[1].Path;
        cat.Packs = new List<PackInfo>
        {
            new() { Key = "3D/Synty/Town", Name = "Town" },
            new() { Key = cat.Assets[1].Path, Name = "My Town", Licence = "Synty EULA", UserEdited = true },
        };
        cat.RekeyPacks();
        var pack = Assert.Single(cat.Packs);
        Assert.Equal("My Town", pack.Name);
        Assert.Equal("3D/Synty/Town", pack.Key);
    }

    // ---- Archive browsing ----
    [Fact]
    public void Archive_contents_skip_clutter_and_extract_with_folders()
    {
        var dir = Path.Combine(Path.GetTempPath(), "al-zip-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var zip = Path.Combine(dir, "Santa_SourceFiles.zip");
            using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                void Add(string name, string text) { using var s = new StreamWriter(z.CreateEntry(name).Open()); s.Write(text); }
                Add("FBX/Santa.obj", "v 0 0 0");
                Add("FBX/Santa.mtl", "newmtl x");
                Add("Textures/Santa.png", "png");
                Add("__MACOSX/FBX/._Santa.obj", "junk");
                Add("FBX/.DS_Store", "junk");
                z.CreateEntry("Empty/");
            }
            var list = ContainerAccess.ArchiveContents(zip);
            Assert.Equal(new[] { "FBX/Santa.mtl", "FBX/Santa.obj", "Textures/Santa.png" }, list.Select(x => x.Path));
            var temp = Path.Combine(dir, "temp");
            var files = ContainerAccess.ExtractArchiveToTemp(zip, new[] { "FBX/Santa.obj", "FBX/Santa.mtl" }, temp);
            Assert.Equal(2, files.Count);
            Assert.Equal(Path.Combine(temp, "FBX", "Santa.obj"), files["FBX/Santa.obj"]);
            Assert.Equal("v 0 0 0", File.ReadAllText(files["FBX/Santa.obj"]));
        }
        finally { Directory.Delete(dir, true); }
    }
}
