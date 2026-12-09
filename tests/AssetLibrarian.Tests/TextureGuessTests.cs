using AssetLibrarian.Core.Preview;

namespace AssetLibrarian.Tests;

public class TextureGuessTests
{
    [Fact]
    public void Picks_the_colour_texture_named_like_the_model() =>
        Assert.Equal("Tex/Chest_diffuse.png", TextureGuess.Pick("Models/Chest.obj",
            new[] { "Tex/Chest_normal.png", "Tex/Chest_diffuse.png", "Tex/Barrel_diffuse.png", "Tex/Chest_spec.png" }));

    [Theory]
    [InlineData("Character_AOMap.png")]
    [InlineData("Character_AO.png")]
    [InlineData("Character AOMap.png")]
    public void Ambient_occlusion_maps_are_not_colour(string name) => Assert.False(TextureGuess.LooksLikeColour(name));

    [Theory]
    [InlineData("booksN.png", MapKind.Normal)]
    [InlineData("booksS.png", MapKind.Specular)]
    [InlineData("booksD", MapKind.Colour)]
    [InlineData("Rock_N.tga", MapKind.Normal)]
    [InlineData("Rock_NRM.png", MapKind.Normal)]
    [InlineData("Rock_Normal.png", MapKind.Normal)]
    [InlineData("rock_roughness.png", MapKind.Roughness)]
    [InlineData("Crate_AO.png", MapKind.Occlusion)]
    [InlineData("Crate_Emissive.png", MapKind.Emission)]
    [InlineData("BUS.png", MapKind.Colour)]
    [InlineData("Glass.png", MapKind.Colour)]
    [InlineData("PotionBottle_Red.png", MapKind.Colour)]
    [InlineData("Chest_diffuse.png", MapKind.Colour)]
    public void Knows_what_each_map_is_for(string name, MapKind kind) => Assert.Equal(kind, TextureGuess.KindOf(name));

    [Fact]
    public void Lavender_blue_image_is_a_normal_map()
    {
        var normal = new Pixels(8, 8); Array.Fill(normal.Data, 0xFF8080FFu);
        var wood = new Pixels(8, 8); Array.Fill(wood.Data, 0xFF7A5230u);
        Assert.True(TextureGuess.LooksLikeNormalMap(normal));
        Assert.False(TextureGuess.LooksLikeNormalMap(wood));
    }

    [Fact]
    public void Single_colour_texture_is_used_even_without_a_name_match() =>
        Assert.Equal("t/wood.png", TextureGuess.Pick("m/Chest.fbx", new[] { "t/wood.png", "t/wood_normal.png" }));

    [Fact]
    public void Many_unrelated_textures_give_no_guess() =>
        Assert.Null(TextureGuess.Pick("m/Chest.fbx", new[] { "a.png", "b.png", "c.png", "d.png", "e.png" }));

    [Fact]
    public void Untextured_model_uses_the_textures_average_colour()
    {
        var px = new Pixels(2, 1);
        px.Data[0] = 0xFFFF0000; px.Data[1] = 0xFFFF0000;
        Assert.Equal(0xFFFF0000u, px.Average);
    }
}
