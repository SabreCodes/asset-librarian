using System.Numerics;
using AssetLibrarian.Core.Preview;

namespace AssetLibrarian.Tests;

public class TextureVariantsTests
{
    [Theory]
    [InlineData("Polygon_Texture_01_A.png", "polygon_texture")]
    [InlineData("Polygon_Texture_04_C.png", "polygon_texture")]
    [InlineData("Generic_01_A.png", "generic")]
    [InlineData("Generic_Decal_Crack_01.png", "generic_decal_crack")]
    [InlineData("Generic_Decal_Letter_B.png", "generic_decal_letter")]
    [InlineData("PolygonHolidays_2025_01.png", "polygonholidays_2025")]
    [InlineData("OldPaper_2.png", "oldpaper")]
    [InlineData("oldpaper.png", "oldpaper")]
    [InlineData("Barrel_Red.png", "barrel")]
    [InlineData("Texture01A.png", "texture")]
    [InlineData("UniversalColorPallette.PNG", "universalcolorpallette")]
    public void Family_drops_only_the_variant_part(string name, string family) => Assert.Equal(family, TextureVariants.Family(name));

    [Fact]
    public void Picker_lists_only_variations_of_the_atlas_the_model_uses()
    {
        var pack = new[]
        {
            "Generic_Decal_Character_QM.png", "Generic_Decal_Crack_01.png", "Generic_Decal_Letter_B.png", "Generic_Decals_Tyre_03.png",
            "Generic_01_A.png", "Generic_01_B.png", "Generic_02_A.png", "Generic_04_C.png", "Generic_01_A_Normal.png",
            "Polygon_Texture_01_A.png",
        };
        var picks = TextureVariants.Of(new[] { "Generic_01_B.png" }, pack, x => x);
        Assert.Equal(new[] { "Generic_01_B.png", "Generic_01_A.png", "Generic_02_A.png", "Generic_04_C.png" }, picks);
    }

    [Fact]
    public void Santa_source_atlas_copies_are_variations_of_each_other()
    {
        var files = Enumerable.Range(1, 4).SelectMany(n => new[] { "A", "B", "C" }.Select(l => $"SourceFiles/Textures/Polygon_Texture_0{n}_{l}.png")).ToList();
        var picks = TextureVariants.Of(new[] { "Polygon_Texture_01_A.png" }, files.Append("SourceFiles/Textures/Alt/Santa_Icon.png"), x => x);
        Assert.Equal(12, picks.Count);
        Assert.Equal("SourceFiles/Textures/Polygon_Texture_01_A.png", picks[0]);
    }

    [Fact]
    public void A_model_without_a_texture_gets_no_variations() =>
        Assert.Empty(TextureVariants.Of(Array.Empty<string>(), new[] { "Generic_01_A.png" }, x => x));

    [Fact]
    public void A_plain_colour_model_gets_no_texture_picker()
    {
        var planks = new PreviewModel();
        planks.Meshes.Add(new PreviewMesh { HasOwnColour = true, Uvs = new[] { Vector2.Zero } });
        planks.Meshes.Add(new PreviewMesh { HasOwnColour = true, Uvs = null });
        Assert.True(TextureVariants.PlainColourOnly(planks));

        var textured = new PreviewModel();
        textured.Meshes.Add(new PreviewMesh { HasOwnColour = true });
        textured.Meshes.Add(new PreviewMesh { Uvs = new[] { Vector2.Zero } }); // grey placeholder material with UVs: could take a texture
        Assert.False(TextureVariants.PlainColourOnly(textured));
    }
}

public class ImageSizeTests
{
    [Fact]
    public void Reads_png_size_from_the_header()
    {
        var png = new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R',
            0, 0, 0x20, 0, 0, 0, 0x10, 0, 8, 6, 0, 0, 0 };
        Assert.Equal((8192, 4096), ImageSize.Read(new MemoryStream(png)));
    }

    [Fact]
    public void Reads_jpeg_size_from_the_frame_header()
    {
        var jpg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 16, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0, 0, 1, 0, 1, 0, 0,
            0xFF, 0xC0, 0, 17, 8, 0x08, 0x00, 0x10, 0x00, 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
        Assert.Equal((4096, 2048), ImageSize.Read(new MemoryStream(jpg)));
    }

    [Fact]
    public void Unknown_formats_give_no_size() => Assert.Null(ImageSize.Read(new MemoryStream(new byte[40])));
}
