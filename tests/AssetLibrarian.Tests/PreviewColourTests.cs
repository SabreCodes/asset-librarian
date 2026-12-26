using System.IO.Compression;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Preview;

namespace AssetLibrarian.Tests;

public sealed class PreviewColourTests : IDisposable
{
    private const string BarnMtl = "newmtl Red\nKd 0.202353 0.042520 0.032067\nnewmtl Roof\nKd 0.3 0.3 0.3\n";
    private const string BarnObj = "mtllib Barn.mtl\nv 0 0 0\nv 1 0 0\nv 0 1 0\nv 2 0 0\nv 3 0 0\nv 2 1 0\nusemtl Red\nf 1 2 3\nusemtl Roof\nf 4 5 6\n";
    private readonly string _root = Directory.CreateTempSubdirectory("al-colour").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    private PreviewModel Load(string mtlHeader)
    {
        File.WriteAllText(Path.Combine(_root, "Barn.mtl"), mtlHeader + BarnMtl);
        var obj = Path.Combine(_root, "Barn.obj");
        File.WriteAllText(obj, BarnObj);
        return ModelPreview.Load(obj);
    }

    [Theory]
    [InlineData("# Blender MTL File: 'Barn.blend'\n# Material Count: 2\n\n")]
    [InlineData("# Blender 4.1.0 MTL File: 'Barn.blend'\n# www.blender.org\n\n")]
    public void Blender_mtl_colours_are_brightened_to_screen_values(string header)
    {
        var m = Load(header);
        Assert.Contains(m.Meshes, x => x.Colour == 0xFF7C3A32); // barn red, not the near-black 0xFF330A08
        Assert.All(m.Meshes, x => Assert.True(x.HasOwnColour)); // a chosen grey stays the model's own: no guessed texture on it
    }

    [Fact]
    public void Mtl_colours_from_other_programs_stay_as_written() =>
        Assert.Contains(Load("# Created by Somebody\n").Meshes, x => x.Colour == 0xFF330A08);

    [Fact]
    public void Only_blender_fbx_files_and_gltf_have_linear_colours()
    {
        string F(string name, string text) { var p = Path.Combine(_root, name); File.WriteAllText(p, text); return p; }
        Assert.True(LinearColours.UsedBy(F("a.fbx", "Kaydara FBX Binary  Creator Blender (stable FBX IO) - 2.79")));
        Assert.False(LinearColours.UsedBy(F("b.fbx", "Kaydara FBX Binary  Creator FBX SDK/FBX Plugins version 2020.2.3")));
        Assert.True(LinearColours.UsedBy(F("c.gltf", "{}")));
        Assert.False(LinearColours.UsedBy(F("d.obj", "v 0 0 0")));
        Assert.False(LinearColours.UsedBy(Path.Combine(_root, "missing.fbx")));
    }

    [Fact]
    public void Obj_inside_an_archive_keeps_its_mtl()
    {
        using (var zip = ZipFile.Open(Path.Combine(_root, "Pack.zip"), ZipArchiveMode.Create))
            foreach (var (name, text) in new[] { ("OBJ/Barn.obj", BarnObj), ("OBJ/Barn.mtl", BarnMtl + "map_Kd Textures/Barn.png\n"), ("Other/Barn.mtl", "newmtl Red\n") })
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open());
                w.Write(text);
            }
        var a = new AssetRecord { Id = "Pack.zip!OBJ/Barn.obj", Path = "Pack.zip", InnerPath = "OBJ/Barn.obj", Name = "Barn.obj", Extension = ".obj" };
        var file = ContainerAccess.LocalFile(a, new LibraryPaths(_root));
        Assert.NotNull(file);
        Assert.Contains("Barn.png", ModelPreview.Load(file).TextureNames);
    }

    [Fact]
    public void Grey_model_finds_the_blend_with_its_name_in_the_same_pack()
    {
        static AssetRecord A(string path, string pack, string? inner = null) => new()
        {
            Id = path + inner, Path = path, InnerPath = inner, Name = Path.GetFileName(inner ?? path), Extension = Path.GetExtension(inner ?? path), PackKey = pack,
        };
        var gun = A("3D/V/Guns/FBX/P90.fbx", "3D/V/Guns");
        var right = A("3D/V/Guns/Blends/p90.blend", "3D/V/Guns");
        var others = new[]
        {
            gun, A("3D/V/Other/P90.blend", "3D/V/Other"), A("3D/V/Guns/Blends/P90_old.blend", "3D/V/Guns"),
            A("3D/V/Guns/Source.zip", "3D/V/Guns", "P90.blend"), A("_ToDelete/P90.blend", "3D/V/Guns"),
        };
        Assert.Null(BlendColours.BlendFor(gun, others));
        Assert.Same(right, BlendColours.BlendFor(gun, others.Append(right)));
    }

    [Fact]
    public void Only_a_model_with_no_colour_and_no_texture_counts_as_plain_grey()
    {
        static PreviewModel M(params PreviewMesh[] meshes) { var m = new PreviewModel(); m.Meshes.AddRange(meshes); return m; }
        Assert.True(BlendColours.IsPlainGrey(M(new PreviewMesh(), new PreviewMesh())));
        Assert.False(BlendColours.IsPlainGrey(M(new PreviewMesh(), new PreviewMesh { HasOwnColour = true })));
        Assert.False(BlendColours.IsPlainGrey(M(new PreviewMesh { Texture = new Pixels(1, 1) })));
        Assert.False(BlendColours.IsPlainGrey(M()));
    }
}
