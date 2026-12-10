using AssetLibrarian.Core.Blender;
using Xunit;

namespace AssetLibrarian.Tests;

public class BlendPackTests
{
    private static BlendPart P(string id, double[] min, double[] max, string? shape = null, string col = "Collection") =>
        new() { Id = id, Name = id, BboxMin = min, BboxMax = max, Shape = shape ?? id, Collection = col };

    [Fact]
    public void Scrolls_get_numbered_names_copies_marked_and_paper_variants()
    {
        var a = BlendPack.Load(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", "scrolls-analysis.json")));
        a.File = "Scrolls.blend";
        var g = BlendPack.Suggest(a);
        Assert.Equal(5, g.Count); // the open scroll and four rolled ones: none sits inside another
        Assert.All(g, x => Assert.Matches(@"^Scroll-\d$", x.Name));
        Assert.Equal(2, g.Count(x => x.DuplicateOf != null)); // Plane.001/.002/.003 are the same shape: keep one
        Assert.All(g.Where(x => x.DuplicateOf != null), x => Assert.False(x.Include));
        Assert.All(g, x => { Assert.Equal(2, x.Images.Count); Assert.True(x.AsVariants); }); // unlinked papers offered as variants
    }

    [Fact]
    public void Wheels_join_the_car_but_cars_side_by_side_stay_apart()
    {
        var a = new BlendAnalysis
        {
            File = "Cars.blend",
            Parts =
            {
                P("Body", new[] { 0.0, 0, 0.3 }, new[] { 4.0, 1.8, 1.5 }),
                P("Wheel.FL", new[] { 0.5, -0.1, 0 }, new[] { 1.2, 0.3, 0.7 }, "wheel"),
                P("Wheel.RR", new[] { 2.8, 1.5, 0 }, new[] { 3.5, 1.9, 0.7 }, "wheel"),
                P("Body2", new[] { 6.0, 0, 0.3 }, new[] { 10.0, 1.8, 1.5 }),
            },
        };
        var g = BlendPack.Suggest(a);
        Assert.Equal(2, g.Count);
        Assert.Equal(new[] { "Body", "Wheel.FL", "Wheel.RR" }, g.Single(x => x.Name == "Body").Parts.OrderBy(x => x));
    }

    [Fact]
    public void Rocks_standing_on_a_flat_tile_belong_to_it_and_tiles_stay_separate()
    {
        var a = new BlendAnalysis
        {
            File = "Tiles.blend",
            Parts =
            {
                P("Tile_A", new[] { 0.0, 0, 0 }, new[] { 4.0, 4, 0.2 }),
                P("Tile_B", new[] { 4.0, 0, 0 }, new[] { 8.0, 4, 0.2 }),
                P("Rock", new[] { 1.0, 1, 0.2 }, new[] { 1.6, 1.5, 0.9 }),
            },
        };
        var g = BlendPack.Suggest(a);
        Assert.Equal(2, g.Count);
        Assert.Contains("Rock", g.Single(x => x.Name == "Tile_A").Parts);
    }
}

public class BlendImportTests
{
    [Fact]
    public void Blend_groups_become_library_groups_with_texture_variants()
    {
        var root = Path.Combine(Path.GetTempPath(), "al-blend-" + Guid.NewGuid().ToString("N"));
        var work = root + "-work";
        try
        {
            var paths = new AssetLibrarian.Core.Model.LibraryPaths(root);
            Directory.CreateDirectory(Path.Combine(work, "images")); Directory.CreateDirectory(Path.Combine(work, "export")); Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(work, "images", "oldpaper.png"), "a");
            File.WriteAllText(Path.Combine(work, "images", "OldPaper_2.png"), "b");
            File.WriteAllText(Path.Combine(work, "export", "Scroll-1.fbx"), "fbx");
            var blend = Path.Combine(root, "~ TO SORT ~", "Scrolls.blend");
            Directory.CreateDirectory(Path.GetDirectoryName(blend)!); File.WriteAllText(blend, "BLENDER");
            var a = new BlendAnalysis
            {
                File = "Scrolls.blend", Folder = work,
                Images = { new BlendImage { Name = "oldpaper.png", File = "oldpaper.png" }, new BlendImage { Name = "OldPaper.png", File = "OldPaper_2.png" } },
            };
            var groups = new List<BlendGroup> { new() { Name = "Scroll-1", Parts = { "Plane" }, Images = { "oldpaper.png", "OldPaper.png" }, AsVariants = true } };
            var r = BlendPack.BuildReview(blend, a, groups, new() { ["Scroll-1"] = "Scroll-1.fbx" }, Path.Combine(work, "export"), Path.Combine(work, "Scrolls.zip"));
            Assert.Equal("Scrolls", r.Name);
            r.Vendor = "Me"; r.Licence = "Bought / custom licence"; r.LicenceConfirmed = true;
            var cat = new AssetLibrarian.Core.Model.Catalogue();
            var res = AssetLibrarian.Core.Import.PackImporter.Apply(r, cat, paths, DateTime.Now);
            Assert.Equal(4, res.Written); // model, two textures and the .blend kept as the pack's source file
            var g = Assert.Single(cat.Groups);
            Assert.EndsWith("Models/Scroll-1.fbx", g.MainId);
            Assert.Equal(2, g.Variants!.Count);
            Assert.Equal("3D/Me/Scrolls/_Source/Scrolls.blend", res.ArchiveMovedTo); // the .blend, not the app's temp zip
            Assert.True(File.Exists(Path.Combine(work, "Scrolls.zip")));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
            try { Directory.Delete(work, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Blend_groups_are_saved_when_no_textures_are_picked()
    {
        var root = Path.Combine(Path.GetTempPath(), "al-blend-" + Guid.NewGuid().ToString("N"));
        var work = root + "-work";
        try
        {
            var paths = new AssetLibrarian.Core.Model.LibraryPaths(root);
            Directory.CreateDirectory(Path.Combine(work, "export")); Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(work, "export", "Rock.fbx"), "fbx");
            var blend = Path.Combine(root, "~ TO SORT ~", "Rocks.blend");
            Directory.CreateDirectory(Path.GetDirectoryName(blend)!); File.WriteAllText(blend, "BLENDER");
            var a = new BlendAnalysis { File = "Rocks.blend", Folder = work };
            var groups = new List<BlendGroup> { new() { Name = "Rock", Parts = { "Rock" } } };
            var r = BlendPack.BuildReview(blend, a, groups, new() { ["Rock"] = "Rock.fbx" }, Path.Combine(work, "export"), Path.Combine(work, "Rocks.zip"));
            r.Vendor = "Me"; r.Licence = "CC0"; r.LicenceConfirmed = true;
            var cat = new AssetLibrarian.Core.Model.Catalogue();
            AssetLibrarian.Core.Import.PackImporter.Apply(r, cat, paths, DateTime.Now);
            var g = Assert.Single(cat.Groups);
            Assert.EndsWith("Rock.fbx", g.MainId);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
            try { Directory.Delete(work, true); } catch (IOException) { }
        }
    }
}

public class AtlasColourTests
{
    private static BlendAnalysis Load(string file) => BlendPack.Load(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", file)));

    [Fact]
    public void Sixteen_books_on_one_sheet_become_one_model_with_sixteen_colours()
    {
        var a = Load("books-analysis.json");
        var g = BlendPack.Suggest(a);
        var book = Assert.Single(g); // the 16 lying copies are left out entirely
        Assert.Equal(16, book.DroppedCopies);
        Assert.Equal(16, book.Colours!.Count);
        Assert.Equal(0.0, book.Colours[0].U, 3); Assert.Equal(0.75, book.Colours[0].V, 3); // top-left square first
        Assert.Contains(book.Colours, c => Math.Abs(c.U - 0.75) < 1e-3 && Math.Abs(c.V) < 1e-3);
        Assert.Equal(16, book.Colours.Select(c => (c.U, c.V)).Distinct().Count());
        Assert.Equal(book.UvShift, new[] { book.Colours[0].U, book.Colours[0].V });
    }

    [Fact]
    public void Open_books_too()
    {
        var g = BlendPack.Suggest(Load("books-open-analysis.json"));
        Assert.Equal(16, Assert.Single(g).Colours!.Count);
    }

    [Fact]
    public void Not_an_even_grid_stays_separate()
    {
        Assert.Null(BlendPack.Grid(new() { new[] { 0.0, 0, 0.3, 0.3 }, new[] { 0.3, 0, 0.6, 0.3 } })); // 0.3 doesn't divide the sheet
        Assert.Null(BlendPack.Grid(new() { new[] { 0.0, 0, 0.4, 0.2 }, new[] { 0.25, 0, 0.65, 0.2 } })); // spills over
        Assert.Equal((0.5, 1.0), BlendPack.Grid(new() { new[] { 0.01, 0.1, 0.24, 0.9 }, new[] { 0.51, 0.1, 0.74, 0.9 } }));
    }
}

public class ShapeJoinTests
{
    [Fact]
    public void Shape_names_come_from_what_differs()
    {
        Assert.Equal("Open", AssetLibrarian.Core.Organising.GroupEdit.ShapeName("Mini_Library_Books.fbx", "Mini_Library_Books_Open.fbx"));
        Assert.Equal("Chair B", AssetLibrarian.Core.Organising.GroupEdit.ShapeName("Table.fbx", "Chair B.fbx"));
        Assert.Equal("Open", AssetLibrarian.Core.Organising.GroupEdit.ShapeName("Mini_Library_Books.fbx", "Mini_Library_Books_Open.fbx"));
    }
}

public class ShapeNameTests
{
    [Fact]
    public void Books_open_is_Open()
    {
        Assert.Equal("Open", AssetLibrarian.Core.Organising.GroupEdit.ShapeName("Mini_Library_Book.fbx", "Mini_Library_Books_Open.fbx"));
        var g = BlendPack.Suggest(BlendPack.Load(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", "books-analysis.json"))));
        Assert.Equal("Mini_Library_Book", g.Single().Name);
    }
}
