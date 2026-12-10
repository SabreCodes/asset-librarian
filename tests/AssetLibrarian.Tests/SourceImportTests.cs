using System.IO.Compression;
using AssetLibrarian.Core.Blender;
using AssetLibrarian.Core.Import;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using AssetLibrarian.Core.Scanning;
using Xunit;

namespace AssetLibrarian.Tests;

/// <summary>Source files on import: a .blend kept as its pack's source file, source zips and folders in any pack, source-only packs.</summary>
public class SourceImportTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "al-srcimp-" + Guid.NewGuid().ToString("N"));
    private readonly string _work;
    private readonly LibraryPaths _paths;
    public SourceImportTests()
    {
        _work = _root + "-work";
        Directory.CreateDirectory(_root); Directory.CreateDirectory(_work);
        _paths = new LibraryPaths(_root);
    }
    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
        try { Directory.Delete(_work, true); } catch (IOException) { }
    }

    private string Zip(string full, params (string Path, string Text)[] files)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        using var z = ZipFile.Open(full, ZipArchiveMode.Create);
        foreach (var (p, t) in files)
        {
            using var w = new StreamWriter(z.CreateEntry(p).Open());
            w.Write(t);
        }
        return full;
    }

    /// <summary>A .blend import as the grouping screen leaves it: one model exported, the .blend as the original.</summary>
    private PackReview BlendReview(string blend)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(blend)!);
        File.WriteAllText(blend, "BLENDER");
        var export = Path.Combine(_work, "export");
        Directory.CreateDirectory(export);
        File.WriteAllText(Path.Combine(export, "Scroll.fbx"), "fbx");
        var a = new BlendAnalysis { File = Path.GetFileName(blend), Folder = _work };
        var r = BlendPack.BuildReview(blend, a, new List<BlendGroup> { new() { Name = "Scroll", Parts = { "Plane" } } },
            new() { ["Scroll"] = "Scroll.fbx" }, export, Path.Combine(_work, "Scrolls.zip"));
        r.Vendor = "yd"; r.Licence = "CC0"; r.LicenceConfirmed = true;
        return r;
    }

    [Fact]
    public void A_kept_blend_in_the_library_moves_into_its_packs_Source_folder_and_undo_puts_it_back()
    {
        var blend = Path.Combine(_root, "~ TO SORT ~", "Scrolls.blend");
        var r = BlendReview(blend);
        Assert.True(r.OriginalIsSource);
        Assert.True(r.KeepArchive); // kept unless you untick it
        var cat = new Catalogue();
        var res = PackImporter.Apply(r, cat, _paths, DateTime.Now);

        Assert.Equal("3D/yd/Scrolls/_Source/Scrolls.blend", res.ArchiveMovedTo);
        Assert.False(File.Exists(blend));
        Assert.Equal("BLENDER", File.ReadAllText(_paths.Full("3D/yd/Scrolls/_Source/Scrolls.blend")));
        var rec = Assert.Single(cat.Imported);
        Assert.Equal("3D/yd/Scrolls/_Source/Scrolls.blend", rec.KeptArchive);
        Assert.Contains("3D/yd/Scrolls/_Source/Scrolls.blend", rec.Files);
        // Same licence as the models it came with.
        Assert.Contains(cat.LicenceLinks, l => l.Members.Contains("3D/yd/Scrolls/_Source/Scrolls.blend") && l.Members.Any(m => m.EndsWith("Scroll.fbx")));

        // The move is logged, so Undo puts the .blend back where it was.
        var ops = new FileOps(_paths);
        var batch = ops.UndoableBatches().Single().Batch;
        Assert.Empty(ops.Undo(batch));
        Assert.True(File.Exists(blend));
        Assert.False(File.Exists(_paths.Full("3D/yd/Scrolls/_Source/Scrolls.blend")));
    }

    [Fact]
    public void A_kept_blend_from_outside_the_library_is_copied_and_the_original_left_alone()
    {
        var blend = Path.Combine(_work, "downloads", "Scrolls.blend");
        var r = BlendReview(blend);
        var res = PackImporter.Apply(r, new Catalogue(), _paths, DateTime.Now);
        Assert.Equal("3D/yd/Scrolls/_Source/Scrolls.blend", res.ArchiveMovedTo);
        Assert.True(File.Exists(blend));
        Assert.True(File.Exists(_paths.Full("3D/yd/Scrolls/_Source/Scrolls.blend")));
    }

    [Fact]
    public void A_blend_not_kept_goes_to_ToDelete_never_deleted()
    {
        var blend = Path.Combine(_root, "~ TO SORT ~", "Scrolls.blend");
        var r = BlendReview(blend);
        r.KeepArchive = false;
        var res = PackImporter.Apply(r, new Catalogue(), _paths, DateTime.Now);
        Assert.Equal("_ToDelete/Imported archives/Scrolls.blend", res.ArchiveMovedTo);
        Assert.True(File.Exists(_paths.Full("_ToDelete/Imported archives/Scrolls.blend")));
    }

    [Fact]
    public void After_a_scan_the_kept_blend_is_a_source_file_of_the_same_pack_with_its_licence()
    {
        var r = BlendReview(Path.Combine(_root, "~ TO SORT ~", "Scrolls.blend"));
        var cat = new Catalogue();
        PackImporter.Apply(r, cat, _paths, DateTime.Now);
        CatalogueStore.Save(_paths, cat);
        var scanned = new Scanner(_root).Scan(cat);
        var b = scanned.Assets.Single(a => a.Name == "Scrolls.blend");
        Assert.Equal("3D/yd/Scrolls", b.PackKey);
        Assert.True(SourceFiles.IsSource(b));
        var pack = Assert.Single(scanned.Packs, p => p.Key == "3D/yd/Scrolls");
        Assert.Equal("CC0", pack.Licence);
        Assert.DoesNotContain(scanned.Packs, p => p.Name.Contains("Scrolls.blend"));
    }

    [Fact]
    public void A_blend_older_versions_kept_in_Archives_joins_the_pack_made_from_it()
    {
        Directory.CreateDirectory(_paths.Full("3D/yd/Scrolls/Models"));
        File.WriteAllText(_paths.Full("3D/yd/Scrolls/Models/Scroll.fbx"), "fbx");
        Directory.CreateDirectory(_paths.Full("_Archives"));
        File.WriteAllText(_paths.Full("_Archives/Scrolls.blend"), "BLENDER");
        var cat = new Catalogue();
        cat.Imported.Add(new ImportedPack { Name = "Scrolls", Vendor = "yd", Licence = "CC0", KeptArchive = "_Archives/Scrolls.blend", Files = { "3D/yd/Scrolls/Models/Scroll.fbx" } });
        var scanned = new Scanner(_root).Scan(cat);
        Assert.Equal("3D/yd/Scrolls", scanned.Assets.Single(a => a.Name == "Scrolls.blend").PackKey);
        Assert.DoesNotContain(scanned.Packs, p => p.Key.StartsWith("_Archives", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void An_archive_with_an_icon_and_a_source_zip_offers_to_keep_the_source_files()
    {
        // Like "Adult Face Plates.rar": just an icon and a source-files zip, no Unity package.
        var inner = Path.Combine(_work, "inner.zip");
        Zip(inner, ("FBX/Face.fbx", "fbx"));
        var outer = Path.Combine(_root, "~ TO SORT ~", "Adult Face Plates.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(outer)!);
        using (var z = ZipFile.Open(outer, ZipArchiveMode.Create))
        {
            z.CreateEntryFromFile(inner, "Adult_Face_Plates_SourceFiles.zip");
            using var w = new StreamWriter(z.CreateEntry("Adult_Face_Plates_ICON.png").Open()); w.Write("png");
        }
        var r = PackImporter.Analyse(outer);
        Assert.Equal(EntryRole.Source, r.Entries.Single(e => e.Name == "Adult_Face_Plates_SourceFiles.zip").Role);
        Assert.Equal(EntryRole.Asset, r.Entries.Single(e => e.Name == "Adult_Face_Plates_ICON.png").Role);
        Assert.True(r.HasSource);
        Assert.Equal(SourceChoice.KeepInSourceFolder, r.Source); // no Unity package to weigh it against: kept by default

        r.Vendor = "Synty"; r.Licence = "Synty EULA"; r.LicenceConfirmed = true;
        PackImporter.Apply(r, new Catalogue(), _paths, DateTime.Now);
        var dest = r.Destination;
        Assert.True(File.Exists(_paths.Full($"{dest}/_Source/Adult_Face_Plates_SourceFiles.zip")));
        Assert.True(File.Exists(_paths.Full($"{dest}/Adult_Face_Plates_ICON.png")));
    }

    [Fact]
    public void Source_files_can_be_left_out_of_a_pack_without_a_Unity_package()
    {
        var zip = Zip(Path.Combine(_root, "~ TO SORT ~", "Crates.zip"), ("Models/Crate.fbx", "fbx"), ("Source/Crate.blend", "b"));
        var r = PackImporter.Analyse(zip);
        Assert.Equal(EntryRole.Source, r.Entries.Single(e => e.Name == "Crate.blend").Role);
        r.Source = SourceChoice.Discard;
        r.Vendor = "Me"; r.Licence = "CC0"; r.LicenceConfirmed = true;
        PackImporter.Apply(r, new Catalogue(), _paths, DateTime.Now);
        Assert.False(Directory.Exists(_paths.Full($"{r.Destination}/_Source")));
        Assert.True(File.Exists(_paths.Full($"{r.Destination}/Models/Crate.fbx")));
    }

    [Fact]
    public void A_download_that_is_all_source_files_is_all_source()
    {
        var zip = Zip(Path.Combine(_root, "~ TO SORT ~", "POLYGON_Generic_SourceFiles_v3.zip"), ("Models/Rock.fbx", "fbx"), ("Textures/Rock.png", "png"));
        var r = PackImporter.Analyse(zip);
        Assert.All(r.Entries, e => Assert.Equal(EntryRole.Source, e.Role));
        var top = Zip(Path.Combine(_root, "~ TO SORT ~", "Rocks.zip"), ("Rocks_SourceFiles/Models/Rock.fbx", "fbx"), ("Rocks_SourceFiles/Textures/Rock.png", "png"));
        Assert.All(PackImporter.Analyse(top).Entries, e => Assert.Equal(EntryRole.Source, e.Role));
    }

    [Theory]
    [InlineData("POLYGON_Generic_SourceFiles_v3", true)]
    [InlineData("POLYGON_Generic_Source_Files", true)]
    [InlineData("PolygonGenericSourceFiles", true)]
    [InlineData("SOURCE FILES", true)]
    [InlineData("SourceFiles", true)]
    [InlineData("ResourceFiles", false)]
    [InlineData("Resources", false)]
    [InlineData("OpenSource Pack", false)]
    public void Source_files_names(string name, bool expected) => Assert.Equal(expected, SourceFiles.IsSourceFilesName(name));

    [Fact]
    public void A_versioned_SourceFiles_zip_in_a_pack_is_on_the_Source_page()
    {
        // "POLYGON - Generic" as an older import left it: the SourceFiles zip at the top of the pack folder.
        var rec = new AssetRecord { Id = "x", Path = "Mixed/Synty/POLYGON - Generic/POLYGON_Generic_SourceFiles_v3.zip", Name = "POLYGON_Generic_SourceFiles_v3.zip", Kind = AssetKind.Archive };
        Assert.True(SourceFiles.IsSource(rec));
        var inner = new AssetRecord { Id = "y", Path = rec.Path, InnerPath = "Models/Rock.fbx", Name = "Rock.fbx", Kind = AssetKind.Model };
        Assert.True(SourceFiles.IsSource(inner));
    }

    [Fact]
    public void A_pack_imported_from_a_source_files_download_is_guessed_source_only_and_your_choice_wins()
    {
        var cat = new Catalogue();
        AssetRecord F(string p) => new() { Id = p, Path = p, Name = Path.GetFileName(p), Kind = Classifier.Classify(p), PackKey = "3D/Synty/Generic" };
        cat.Assets.Add(F("3D/Synty/Generic/Models/Rock.fbx"));
        cat.Assets.Add(F("3D/Synty/Generic/Textures/Rock.png"));
        cat.Packs.Add(new PackInfo { Key = "3D/Synty/Generic" });
        cat.Imported.Add(new ImportedPack { SourceName = "POLYGON_Generic_SourceFiles_v3.zip", Files = { "3D/Synty/Generic/Models/Rock.fbx" } });
        SourceFiles.MarkSourcePacks(cat);
        var pack = cat.Packs[0];
        Assert.True(pack.IsSourceOnly);
        Assert.True(SourceFiles.IsSource(cat.Assets[1], SourceFiles.SourcePackKeys(cat)));

        pack.SourceOnly = false; // you said no
        SourceFiles.MarkSourcePacks(cat);
        Assert.False(pack.IsSourceOnly);
        Assert.False(SourceFiles.IsSource(cat.Assets[1], SourceFiles.SourcePackKeys(cat)));

        // A pack with a Unity package is never guessed: the package is what you use in a game.
        pack.SourceOnly = null;
        cat.Assets.Add(F("3D/Synty/Generic/Generic.unitypackage"));
        SourceFiles.MarkSourcePacks(cat);
        Assert.False(pack.IsSourceOnly);
        pack.SourceOnly = true;
        Assert.False(SourceFiles.IsSource(cat.Assets[2], SourceFiles.SourcePackKeys(cat))); // and stays in the Library when you mark the pack
    }

    [Fact]
    public void Pack_source_choice_survives_a_rescan()
    {
        Directory.CreateDirectory(_paths.Full("3D/Me/Rocks/Models"));
        File.WriteAllText(_paths.Full("3D/Me/Rocks/Models/Rock.fbx"), "fbx");
        var first = new Scanner(_root).Scan(null);
        first.Packs.Single().SourceOnly = true;
        var again = new Scanner(_root).Scan(first);
        Assert.True(again.Packs.Single().IsSourceOnly);
    }
}
