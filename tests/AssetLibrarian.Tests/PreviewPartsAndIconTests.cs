using AssetLibrarian.Core.Import;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Preview;
using Xunit;

namespace AssetLibrarian.Tests;

/// <summary>Part picker (one object of a model file) and the pack icon shown when an import opens.</summary>
public class PreviewPartsAndIconTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "al-parts-" + Guid.NewGuid().ToString("N"));
    public PreviewPartsAndIconTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private static PreviewMesh Mesh(string? node, string? mesh, float x = 0) => new()
    {
        NodeName = node, MeshName = mesh,
        Positions = new[] { new System.Numerics.Vector3(x, 0, 0), new System.Numerics.Vector3(x + 1, 0, 0), new System.Numerics.Vector3(x, 1, 0) },
        Indices = new[] { 0, 1, 2 },
    };

    [Fact]
    public void Parts_are_named_objects_with_their_meshes_together()
    {
        var m = new PreviewModel();
        m.Meshes.Add(Mesh("Crate", "Crate_Wood"));
        m.Meshes.Add(Mesh("Crate", "Crate_Metal")); // second material of the same object
        m.Meshes.Add(Mesh("Lid_$AssimpFbx$_Translation", "Lid"));
        m.Meshes.Add(Mesh("RootNode", "Barrel"));
        m.Meshes.Add(Mesh("", ""));
        Assert.Equal(new[] { "Barrel", "Crate", "Lid", "Part 5" }, PreviewParts.Names(m));

        var crate = PreviewParts.Only(m, "Crate");
        Assert.Equal(2, crate.Meshes.Count);
        Assert.Same(m.Meshes[0], crate.Meshes[0]); // same meshes, so textures set on them carry over
        Assert.Same(m, PreviewParts.Only(m, PreviewParts.Whole));
        Assert.Same(m, PreviewParts.Only(m, "Not there"));
    }

    [Fact]
    public void Parts_sort_with_numbers_counted()
    {
        var m = new PreviewModel();
        foreach (var n in new[] { "Plank.9", "Plank.10", "Plank.1", "Plank.11", "plank.2", "Board" }) m.Meshes.Add(Mesh(n, n));
        Assert.Equal(new[] { "Board", "Plank.1", "plank.2", "Plank.9", "Plank.10", "Plank.11" }, PreviewParts.Names(m));
    }

    [Theory]
    [InlineData(0.95f, 0.85f, 0.6f, true)]   // cream wood (Diffuse BSDF colour)
    [InlineData(0.8f, 0.3f, 0.1f, true)]     // orange paint
    [InlineData(0.1f, 0.1f, 0.1f, true)]     // black metal
    [InlineData(0.8f, 0.8f, 0.8f, false)]    // Blender's default grey
    [InlineData(1f, 1f, 1f, false)]          // white placeholder (texture expected)
    public void Own_colour_means_a_tint_or_dark(float r, float g, float b, bool real) =>
        Assert.Equal(real, ModelPreview.IsRealColour(r, g, b));

    [Fact]
    public void One_object_has_nothing_to_pick()
    {
        var m = new PreviewModel();
        m.Meshes.Add(Mesh("Chair", "Chair_A"));
        m.Meshes.Add(Mesh("Chair", "Chair_B"));
        Assert.Single(PreviewParts.Names(m));
    }

    [Fact]
    public void Obj_file_objects_become_parts_and_one_renders_alone()
    {
        var obj = Path.Combine(_root, "two.obj");
        File.WriteAllText(obj, """
            o Crate
            v 0 0 0
            v 1 0 0
            v 0 1 0
            f 1 2 3
            o Lid
            v 5 0 0
            v 6 0 0
            v 5 1 0
            f 4 5 6

            """);
        var m = ModelPreview.Load(obj);
        var names = PreviewParts.Names(m);
        Assert.Contains("Crate", names);
        Assert.Contains("Lid", names);
        var lid = PreviewParts.Only(m, "Lid");
        Assert.Single(lid.Meshes);
        Assert.All(lid.Meshes[0].Positions, p => Assert.True(p.X >= 5));
        var img = ModelPreview.Render(lid, 64, 64);
        Assert.Contains(img.Data, px => px != 0); // framed on the lid alone, so it's on screen
    }

    [Fact]
    public void Obj_material_colour_is_kept_as_its_own_colour()
    {
        File.WriteAllText(Path.Combine(_root, "plank.mtl"), "newmtl Cream\nKd 0.95 0.85 0.6\nnewmtl Grey\nKd 0.8 0.8 0.8\n");
        var obj = Path.Combine(_root, "plank.obj");
        File.WriteAllText(obj, "mtllib plank.mtl\no Plank\nusemtl Cream\nv 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\no Box\nusemtl Grey\nv 2 0 0\nv 3 0 0\nv 2 1 0\nf 4 5 6\n");
        var m = ModelPreview.Load(obj);
        Assert.True(m.Meshes.Single(x => PreviewParts.NameOf(x, 0) == "Plank").HasOwnColour);
        Assert.False(m.Meshes.Single(x => PreviewParts.NameOf(x, 0) == "Box").HasOwnColour);
    }

    private static ReviewEntry E(string inner, long size = 1000, EntryRole role = EntryRole.Asset) => new()
    {
        Path = "Pack/" + inner, Inner = inner, Size = size, Role = role, Kind = AssetKind.Texture, Include = true,
    };

    [Fact]
    public void Pack_icon_is_found_near_the_top()
    {
        var entries = new[]
        {
            E("Textures/Crate_Albedo.png"), E("Models/Crate.fbx"), E("POLYGON_Farm_Icon.png", 5000), E("Screenshots/Screenshot_01.jpg"),
        };
        Assert.Equal("POLYGON_Farm_Icon.png", PackIcon.Find(entries)?.Inner);
        Assert.Equal("Screenshots/Screenshot_01.jpg", PackIcon.Find(entries.Where(e => !e.Inner.Contains("Icon")))?.Inner);
        Assert.Equal("Preview.jpg", PackIcon.Find(new[] { E("Preview.jpg"), E("readme.txt") })?.Inner);
        Assert.Equal("PackPreview.png", PackIcon.Find(new[] { E("PackPreview.png") })?.Inner); // camel case words
        Assert.True(PackIcon.IsPicture("Crates_Icon.png"));
        Assert.False(PackIcon.IsPicture("Crate_Wood.png")); // a texture, offered in the Texture picker
    }

    [Fact]
    public void No_pack_icon_from_textures_deep_folders_junk_or_icon_sets()
    {
        Assert.Null(PackIcon.Find(new[] { E("Textures/Wood.png"), E("Models/Chair.fbx") }));
        Assert.Null(PackIcon.Find(new[] { E("Assets/UI/Icons/icon_sword.png") })); // too deep
        Assert.Null(PackIcon.Find(new[] { E("__MACOSX/._Icon.png", role: EntryRole.Junk) }));
        Assert.Null(PackIcon.Find(new[] { E("Icon.txt") })); // not a picture
        // An icon set: lots of "icon" pictures one folder down, none at the top.
        var set = Enumerable.Range(1, 30).Select(i => E($"Icons/icon_{i}.png")).ToArray();
        Assert.Null(PackIcon.Find(set));
        Assert.Equal("Icon.png", PackIcon.Find(set.Append(E("Icon.png")))?.Inner);
    }
}
