using AssetLibrarian.Core.Preview;
using Xunit;

namespace AssetLibrarian.Tests;

public class MaterialListTests
{
    // Trimmed from Synty's MaterialList_PolygonHolidays2025.txt (CRLF line ends, as shipped).
    private const string Sample =
        "-------------------\r\nFolder Name: Prefabs\r\n-------------------\r\n" +
        "Prefab Name: SM_Bld_Wall_Lights_String_01\r\n    Mesh Name: SM_Bld_Wall_Lights_String_01\r\n        Slot: Polygon_Holidays_2025_BlinkingLights_01\r\n" +
        "            Albedo: PolygonHolidays_2025_01.png (_Albedo_Map)\r\n            _Scrolling_Emission_Map: Blinking_Lights_01.png (_Scrolling_Emission_Map)\r\n\r\n" +
        "Prefab Name: SM_Prop_Reindeer_01\r\n    Mesh Name: SM_Prop_Reindeer_01\r\n        Slot: Polygon_Holidays_2025_01\r\n" +
        "            Albedo: PolygonHolidays_2025_01.png (_BaseMap)\r\n            Emission: PolygonHolidays_2025_Emission_01.png (_EmissionMap)\r\n" +
        "            Albedo: PolygonHolidays_2025_01.png (_MainTex)\r\n\r\n" +
        "Prefab Name: SM_Prop_Snowman_01\r\n    Mesh Name: SM_Prop_Snowman_01\r\n        Slot: Polygon_Holidays_2025_01\r\n            Albedo: PolygonHolidays_2025_01.png (_BaseMap)\r\n" +
        "    Mesh Name: SM_Prop_Snowman_01_Hat_01\r\n        Slot: PolygonGeneric_01\r\n            Albedo: PolygonGeneric_Texture_01.png (_BaseMap)\r\n";

    [Fact]
    public void Finds_the_albedo_not_the_effect_maps()
    {
        var map = MaterialList.Parse(Sample);
        Assert.Equal("PolygonHolidays_2025_01.png", MaterialList.TextureFor(map, "3D/Synty/POLYGON Holiday 2025/FBX/SM_Prop_Reindeer_01.fbx"));
        Assert.Equal("PolygonHolidays_2025_01.png", MaterialList.TextureFor(map, "SM_Bld_Wall_Lights_String_01.fbx"));
        // One prefab, two meshes, two textures: each mesh gets its own, the model's name gives the first.
        Assert.Equal("PolygonHolidays_2025_01.png", MaterialList.TextureFor(map, "SM_Prop_Snowman_01.fbx"));
        Assert.Equal("PolygonGeneric_Texture_01.png", MaterialList.TextureFor(map, "SM_Prop_Snowman_01.fbx", "SM_Prop_Snowman_01_Hat_01", "Hat node"));
        Assert.Equal("PolygonHolidays_2025_01.png", MaterialList.TextureFor(map, "SM_Prop_Snowman_01.fbx", null, "SM_Prop_Snowman_01"));
        Assert.True(MaterialList.Covers(map, "Other.fbx", new[] { "SM_Prop_Snowman_01_Hat_01" }));
        Assert.False(MaterialList.Covers(map, "Other.fbx", new string?[] { null, "Nope" }));
        Assert.Null(MaterialList.TextureFor(map, "SM_Prop_Unknown_01.fbx"));
        Assert.True(MaterialList.IsMaterialList("MaterialList_PolygonHolidays2025.txt"));
        Assert.False(MaterialList.IsMaterialList("Readme.txt"));
    }
}
