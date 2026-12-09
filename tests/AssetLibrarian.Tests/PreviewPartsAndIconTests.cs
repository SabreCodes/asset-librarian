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
        Assert.Equal(new[] { "Crate", "Lid", "Barrel", "Part 5" }, PreviewParts.Names(m));

        var crate = PreviewParts.Only(m, "Crate");
        Assert.Equal(2, crate.Meshes.Count);
        Assert.Same(m.Meshes[0], crate.Meshes[0]); // same meshes, so textures set on them carry over
        Assert.Same(m, PreviewParts.Only(m, PreviewParts.Whole));
        Assert.Same(m, PreviewParts.Only(m, "Not there"));
    }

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
