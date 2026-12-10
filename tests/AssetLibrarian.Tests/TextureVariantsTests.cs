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
