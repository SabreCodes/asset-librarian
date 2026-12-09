using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Scanning;

namespace AssetLibrarian.Tests;

public class SourceFilesTests : IDisposable
{
    private readonly string _lib = Path.Combine(Path.GetTempPath(), "al-src-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_lib, true); } catch (IOException) { } }

    private void Write(string rel, string text = "x")
    {
        var full = Path.Combine(_lib, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private static AssetRecord Rec(string path, string? inner = null) => new()
    {
        Id = inner == null ? path : $"{path}::{inner}", Path = path, InnerPath = inner,
        Name = Path.GetFileName(inner ?? path), Kind = Classifier.Classify(inner ?? path),
    };

    [Theory]
    [InlineData("3D/Synty/POLYGON Xmas/_Source/Characters/SM_Chr_Santa.fbx")]
    [InlineData("3D/Synty/POLYGON Xmas/_Source/POLYGON_Xmas_SourceFiles.zip")]
    [InlineData("3D/Synty/POLYGON Xmas/POLYGON_Xmas_SourceFiles.zip")]
    [InlineData("3D/Synty/POLYGON Xmas/SourceFiles/Textures/Palette.png")]
    [InlineData("3D/Kenney/Cars/Source/car.psd")]
    [InlineData("3D/Unknown/Crates/Models/Crates.blend")]
    [InlineData("2D/Unknown/Icons/icons.kra")]
    [InlineData("_Blend Sources/_Inbox/Crates.blend")]
    public void Editable_originals_and_source_folders_are_source(string path) =>
        Assert.True(SourceFiles.IsSource(Rec(path)));

    [Theory]
    [InlineData("3D/Synty/POLYGON Xmas/Models/SM_Chr_Santa.fbx")]
    [InlineData("3D/Synty/POLYGON Xmas/Textures/Palette.png")]
    [InlineData("Unity Packages/Synty/POLYGON_Xmas_Unity_2022_3.unitypackage")]
    [InlineData("_Archives/Crates.zip")]
    [InlineData("3D/Unknown/Resources/rock.fbx")] // "Resources" contains "source" but isn't a source folder
    [InlineData("3D/Unknown/OpenSource Pack/rock.fbx")]
    public void Game_ready_files_are_not_source(string path) =>
        Assert.False(SourceFiles.IsSource(Rec(path)));

    [Fact]
    public void Files_inside_a_zip_count_by_their_inner_path()
    {
        Assert.True(SourceFiles.IsSource(Rec("~ TO SORT ~/Synty - POLYGON Xmas.zip", "POLYGON_Xmas_SourceFiles/FBX/SM_Chr_Santa.fbx")));
        Assert.False(SourceFiles.IsSource(Rec("~ TO SORT ~/Synty - POLYGON Xmas.zip", "Models/SM_Chr_Santa.fbx")));
        // The zip itself is a download, not source.
        Assert.False(SourceFiles.IsSource(Rec("~ TO SORT ~/Synty - POLYGON Xmas.zip")));
    }

    [Fact]
    public void A_scanned_library_splits_into_library_and_source_without_moving_anything()
    {
        Write("3D/Synty/POLYGON Xmas/Models/SM_Chr_Santa.fbx");
        Write("3D/Synty/POLYGON Xmas/_Source/FBX/SM_Chr_Santa.fbx");
        Write("3D/Unknown/Crates/Models/Planks.fbx");
        Write("3D/Unknown/Crates/Source/Crates.blend");
        var before = Directory.GetFiles(_lib, "*", SearchOption.AllDirectories).Order().ToList();

        var cat = new Scanner(_lib).Scan(null);
        var source = cat.Assets.Where(SourceFiles.IsSource).Select(a => a.Path).Order().ToList();
        var library = cat.Assets.Where(a => !SourceFiles.IsSource(a)).Select(a => a.Path).Order().ToList();

        Assert.Equal(new[] { "3D/Synty/POLYGON Xmas/_Source/FBX/SM_Chr_Santa.fbx", "3D/Unknown/Crates/Source/Crates.blend" }, source);
        Assert.Equal(new[] { "3D/Synty/POLYGON Xmas/Models/SM_Chr_Santa.fbx", "3D/Unknown/Crates/Models/Planks.fbx" }, library);
        Assert.Equal(before, Directory.GetFiles(_lib, "*", SearchOption.AllDirectories).Order().ToList());
    }

    [Fact]
    public void Parked_blends_are_listed_with_their_old_pack_but_stay_out_of_the_catalogue()
    {
        Write("3D/Unknown/Crates/Models/Planks.fbx");
        Write("_Blend Sources/3D/Unknown/Crates/Crates.blend");
        Write("_Blend Sources/~ TO SORT ~/Trees/Trees.blend");
        Write("_Blend Sources/~ TO SORT ~/Trees/Thumbs.db");

        var cat = new Scanner(_lib).Scan(null);
        Assert.DoesNotContain(cat.Assets, a => a.Path.StartsWith("_Blend Sources/", StringComparison.Ordinal));

        var parked = SourceFiles.ListBlendSources(new LibraryPaths(_lib));
        Assert.Equal(2, parked.Count);
        var crates = parked.Single(a => a.Name == "Crates.blend");
        Assert.Equal("_Blend Sources/3D/Unknown/Crates/Crates.blend", crates.Path);
        Assert.Equal("3D/Unknown/Crates", crates.PackKey);
        Assert.Equal(AssetKind.SourceArt, crates.Kind);
        Assert.Equal("~ TO SORT ~/Trees", parked.Single(a => a.Name == "Trees.blend").PackKey);
        Assert.All(parked, a => Assert.True(SourceFiles.IsSource(a)));
    }

    [Fact]
    public void Packs_left_with_only_parked_blends_still_get_a_pack_entry()
    {
        Write("3D/Unknown/Crates/Models/Planks.fbx");
        Write("_Blend Sources/3D/Unknown/Crates/Crates.blend");   // its pack still has a scanned file
        Write("_Blend Sources/3D/Kenney/Trees/Trees.blend");      // its pack has nothing else left
        Write("_Blend Sources/3D/Kenney/Trees/Bushes.blend");
        Write("_Blend Sources/~ TO SORT ~/Rocks/Rocks.blend");

        var cat = new Scanner(_lib).Scan(null);
        var extra = SourceFiles.ParkedOnlyPacks(SourceFiles.ListBlendSources(new LibraryPaths(_lib)), cat.Packs).OrderBy(p => p.Key, StringComparer.Ordinal).ToList();

        Assert.Equal(new[] { "3D/Kenney/Trees", "~ TO SORT ~/Rocks" }, extra.Select(p => p.Key));
        var trees = extra[0];
        Assert.Equal(("Trees", "Kenney", "3D", 2), (trees.Name, trees.Vendor, trees.Domain, trees.FileCount));
        Assert.Equal(("Rocks", "Unknown", "Mixed"), (extra[1].Name, extra[1].Vendor, extra[1].Domain));
        Assert.DoesNotContain(cat.Packs, p => p.Key == "3D/Kenney/Trees"); // made up for the picker, never saved
    }

    [Fact]
    public void No_blend_sources_folder_gives_an_empty_list() =>
        Assert.Empty(SourceFiles.ListBlendSources(new LibraryPaths(_lib)));
}
