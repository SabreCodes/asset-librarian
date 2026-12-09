using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using Xunit;

namespace AssetLibrarian.Tests;

public class V2Tests
{
    private static AssetRecord A(string path, AssetKind kind, params string[] refs) => new()
    {
        Id = path, Path = path, Name = Path.GetFileName(path), Extension = Path.GetExtension(path), Kind = kind,
        PackKey = "3D/Synty/Pack", ReferencedFiles = refs.Length > 0 ? refs.ToList() : null,
    };

    [Fact]
    public void Base_assets_hide_their_textures_but_lonely_textures_stay()
    {
        var cat = new Catalogue
        {
            Assets =
            {
                A("3D/Synty/Pack/Models/Car.fbx", AssetKind.Model, "Car_Albedo.png"),
                A("3D/Synty/Pack/Textures/Car_Albedo.png", AssetKind.Texture),
                A("3D/Synty/Pack/Textures/Sky.png", AssetKind.Texture),
            },
        };
        var idx = new GroupIndex(cat, new RelationFinder(cat));
        Assert.True(idx.IsRelatedOnly("3D/Synty/Pack/Textures/Car_Albedo.png"));
        Assert.False(idx.IsRelatedOnly("3D/Synty/Pack/Textures/Sky.png"));
        Assert.Equal(new[] { "3D/Synty/Pack/Textures/Car_Albedo.png" }, idx.GroupFor("3D/Synty/Pack/Models/Car.fbx")!.RelatedIds);
    }

    [Fact]
    public void Obj_follows_its_mtl_to_the_texture()
    {
        var cat = new Catalogue
        {
            Assets =
            {
                A("3D/Synty/Pack/PotionBottle_Red.obj", AssetKind.Model),
                A("3D/Synty/Pack/PotionBottle_Red.mtl", AssetKind.Material, "map_Kd Potion_Red.png"),
                A("3D/Synty/Pack/Potion_Red.png", AssetKind.Texture),
                A("3D/Synty/Pack/Potion_Blue.png", AssetKind.Texture),
            },
        };
        var idx = new GroupIndex(cat, new RelationFinder(cat));
        Assert.Equal(new[] { "3D/Synty/Pack/PotionBottle_Red.mtl", "3D/Synty/Pack/Potion_Red.png" },
                     idx.GroupFor("3D/Synty/Pack/PotionBottle_Red.obj")!.RelatedIds);
        Assert.False(idx.IsRelatedOnly("3D/Synty/Pack/Potion_Blue.png"));
    }

    [Fact]
    public void Saved_group_with_missing_model_no_longer_hides_textures()
    {
        var cat = new Catalogue
        {
            Assets = { A("3D/Synty/Pack/Paper.png", AssetKind.Texture) },
            Groups = { new AssetGroup { Name = "Gone", MainId = "3D/Synty/Pack/Gone.fbx", RelatedIds = { "3D/Synty/Pack/Paper.png" } } },
        };
        var idx = new GroupIndex(cat, new RelationFinder(cat));
        Assert.False(idx.IsRelatedOnly("3D/Synty/Pack/Paper.png"));
    }

    [Fact]
    public void Saved_groups_win_and_follow_moves()
    {
        var cat = new Catalogue
        {
            Assets = { A("_Inbox/Scrolls/Scroll open.fbx", AssetKind.Model), A("_Inbox/Scrolls/OldPaper.png", AssetKind.Texture), A("_Inbox/Scrolls/oldpaper2.png", AssetKind.Texture) },
            Groups =
            {
                new AssetGroup
                {
                    Name = "Scroll open", MainId = "_Inbox/Scrolls/Scroll open.fbx", Confirmed = true,
                    Variants = new() { new() { Name = "Paper 1", TextureIds = { "_Inbox/Scrolls/OldPaper.png" } }, new() { Name = "Paper 2", TextureIds = { "_Inbox/Scrolls/oldpaper2.png" } } },
                },
            },
        };
        var idx = new GroupIndex(cat, new RelationFinder(cat));
        Assert.True(idx.IsRelatedOnly("_Inbox/Scrolls/oldpaper2.png"));
        cat.RenamePath("_Inbox/Scrolls/oldpaper2.png", "3D/Misc/Scrolls/Textures/oldpaper2.png");
        Assert.Equal("3D/Misc/Scrolls/Textures/oldpaper2.png", cat.Groups[0].Variants![1].TextureIds[0]);
    }

    [Theory]
    [InlineData("3D/Synty/POLYGON Xmas/Models/SM_Prop_PotionBottle_01.fbx", AssetKind.Model, "Prop/Container")]
    [InlineData("3D/Synty/POLYGON Xmas/Models/SM_Veh_Car_Sedan_01.fbx", AssetKind.Model, "Vehicle/Car")]
    [InlineData("3D/Synty/POLYGON Xmas/Models/SM_Veh_Car_Sedan_01.fbx", AssetKind.Model, "Season/Christmas")]
    [InlineData("Audio/Sonniss/Footsteps/Gravel_Step_01.wav", AssetKind.Audio, "Sound/Footsteps")]
    public void Tag_suggestions(string path, AssetKind kind, string expected) =>
        Assert.Contains(expected, TagSuggester.Suggest(new AssetRecord { Path = path, Name = Path.GetFileName(path), Kind = kind }));

    [Fact]
    public void Audio_gets_no_model_tags_and_broad_tags_match_sub_tags()
    {
        var t = TagSuggester.Suggest(new AssetRecord { Path = "Audio/Car_Door_Close.wav", Name = "Car_Door_Close.wav", Kind = AssetKind.Audio });
        Assert.DoesNotContain("Vehicle/Car", t);
        Assert.Contains("Sound/Door", t);
        Assert.True(Tags.Matches("Vehicle/Car", "vehicle"));
        Assert.True(Tags.Matches("Vehicle/Car", "car"));
        Assert.False(Tags.Matches("Vehicle/Car", "Vehicle/Bus"));
        Assert.Equal(new[] { "Vehicle/Car", "Christmas" }, Tags.Parse("vehicle/car, christmas, Vehicle/Car"));
    }

    [Fact]
    public void Old_single_library_setting_becomes_a_library_entry()
    {
        var f = Path.Combine(Path.GetTempPath(), "al-set-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(f, "{\"LibraryRoot\": \"" + Path.Combine(Path.GetTempPath(), "~ My Assets ~").Replace("\\", "\\\\") + "\"}");
        try
        {
            var s = AppSettings.Load(f);
            Assert.Equal("My Assets", s.Libraries.Single().Name);
            s.AddLibrary(Path.Combine(Path.GetTempPath(), "~ My Assets ~"), "Main");
            Assert.Equal("Main", s.Libraries.Single().Name);
        }
        finally { File.Delete(f); }
    }

    [Fact]
    public void Old_unity_project_setting_becomes_a_project_once()
    {
        var f = Path.Combine(Path.GetTempPath(), "al-set-" + Guid.NewGuid().ToString("N") + ".json");
        var unity = Path.Combine(Path.GetTempPath(), "MyGame");
        File.WriteAllText(f, "{\"UnityProject\": \"" + unity.Replace("\\", "\\\\") + "\"}");
        try
        {
            var s = AppSettings.Load(f);
            Assert.Equal("MyGame", s.Projects.Single().Name);
            Assert.False(s.SetupDone);
            s.Save(f);
            Assert.Single(AppSettings.Load(f).Projects);
        }
        finally { File.Delete(f); }
    }
}
