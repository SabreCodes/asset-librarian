using System.IO.Compression;
using AssetLibrarian.Core.Import;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using AssetLibrarian.Core.Scanning;
using Xunit;

namespace AssetLibrarian.Tests;

public class ImportReviewTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "al-imp-" + Guid.NewGuid().ToString("N"));
    private readonly LibraryPaths _paths;
    public ImportReviewTests() { Directory.CreateDirectory(_root); _paths = new LibraryPaths(_root); }
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private string Zip(string rel, params (string Path, string Text)[] files)
    {
        var full = Path.Combine(_root, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        using var z = ZipFile.Open(full, ZipArchiveMode.Create);
        foreach (var (p, t) in files)
        {
            using var w = new StreamWriter(z.CreateEntry(p).Open());
            w.Write(t);
        }
        return full;
    }

    [Fact]
    public void Review_sorts_junk_links_licence_and_assets()
    {
        var zip = Zip("~ TO SORT ~/Kenney Cars.zip",
            ("Kenney Cars/Models/Car.fbx", "fbx"), ("Kenney Cars/Textures/Car.png", "png"),
            ("Kenney Cars/License.txt", "Creative Commons Zero, CC0"), ("Kenney Cars/Donate.url", "[InternetShortcut]"),
            ("__MACOSX/Kenney Cars/._Car.fbx", "x"), ("Kenney Cars/.DS_Store", "x"));
        var r = PackImporter.Analyse(zip);
        EntryRole Role(string name) => r.Entries.Single(e => e.Name == name).Role;
        Assert.Equal(EntryRole.Asset, Role("Car.fbx"));
        Assert.Equal(EntryRole.Licence, Role("License.txt"));
        Assert.Equal(EntryRole.Link, Role("Donate.url"));
        Assert.Equal(EntryRole.Junk, Role("._Car.fbx"));
        Assert.Equal(EntryRole.Junk, Role(".DS_Store"));
        Assert.False(r.Entries.Single(e => e.Name == "Donate.url").Include);
        Assert.Equal("Models/Car.fbx", r.Entries.Single(e => e.Name == "Car.fbx").Inner);
        Assert.Contains("CC0", r.Licence);
        Assert.Null(r.Blocker);
    }

    [Fact]
    public void Import_extracts_ticked_files_stores_licence_once_and_quarantines_archive()
    {
        var cat = new Catalogue();
        var a = Zip("~ TO SORT ~/Pack A.zip", ("A/Models/Rock.fbx", "fbx"), ("A/License.txt", "CC0 licence text"), ("__MACOSX/A/._Rock.fbx", "x"));
        var b = Zip("~ TO SORT ~/Pack B.zip", ("B/Tree.fbx", "fbx"), ("B/LICENSE.txt", "CC0 licence text"));

        var ra = PackImporter.Analyse(a); ra.Vendor = "Kenney";
        var res = PackImporter.Apply(ra, cat, _paths, DateTime.Now);
        Assert.Equal(1, res.Written);
        Assert.True(File.Exists(_paths.Full($"{ra.Destination}/Models/Rock.fbx")));
        Assert.False(Directory.Exists(_paths.Full($"{ra.Destination}/__MACOSX")));
        Assert.False(File.Exists(_paths.Full($"{ra.Destination}/License.txt"))); // licence lives in _Licenses, not beside the files
        Assert.StartsWith("_Licenses/", res.Record.LicenceFile);
        Assert.Equal("_ToDelete/Imported archives/Pack A.zip", res.ArchiveMovedTo);
        Assert.True(File.Exists(_paths.Full("_ToDelete/Imported archives/Pack A.zip"))); // moved, not deleted

        var rb = PackImporter.Analyse(b); rb.KeepArchive = true;
        var res2 = PackImporter.Apply(rb, cat, _paths, DateTime.Now);
        Assert.Equal(res.Record.LicenceFile, res2.Record.LicenceFile); // identical licence stored once
        Assert.Single(Directory.GetFiles(Path.Combine(_root, "_Licenses")));
        Assert.Equal("_Archives/Pack B.zip", res2.Record.KeptArchive);
    }

    [Fact]
    public void Pack_without_licence_is_blocked_until_one_is_confirmed()
    {
        var cat = new Catalogue();
        var z = Zip("~ TO SORT ~/Sonniss Doors.zip", ("Doors/Door_Open_01.wav", "RIFF"), ("Doors/Door_Close_01.wav", "RIFF"));
        var r = PackImporter.Analyse(z);
        Assert.NotNull(r.Blocker);
        Assert.Throws<InvalidOperationException>(() => PackImporter.Apply(r, cat, _paths, DateTime.Now));

        r.Licence = "Sonniss GDC licence"; r.Vendor = "Sonniss"; r.LicenceConfirmed = true;
        Assert.Null(r.Blocker);
        var res = PackImporter.Apply(r, cat, _paths, DateTime.Now);
        var text = File.ReadAllText(_paths.Full(res.Record.LicenceFile!));
        Assert.Contains("Asset Librarian licence: Sonniss GDC licence", text);
        Assert.Contains("Asset Librarian vendor: Sonniss", text);
        Assert.Single(cat.LicenceLinks);
        Assert.Equal(2, cat.LicenceLinks[0].Members.Count);
    }

    [Fact]
    public void Licence_picked_from_pc_is_copied_not_moved()
    {
        var cat = new Catalogue();
        var outside = Path.Combine(_root + "-pc", "Sonniss licence.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(outside)!);
        File.WriteAllText(outside, "Asset Librarian licence: Sonniss GDC licence\nAsset Librarian vendor: Sonniss\n");
        try
        {
            var z = Zip("~ TO SORT ~/Footsteps.zip", ("Footsteps/Step_01.wav", "RIFF"));
            var r = PackImporter.Analyse(z);
            r.LicenceFromFile = outside;
            Assert.Null(r.Blocker);
            var res = PackImporter.Apply(r, cat, _paths, DateTime.Now);
            Assert.True(File.Exists(outside));
            Assert.Equal("_Licenses/Sonniss licence.txt", res.Record.LicenceFile);
        }
        finally { Directory.Delete(Path.GetDirectoryName(outside)!, true); }
    }

    [Fact]
    public void Source_files_need_a_choice_when_a_unitypackage_is_there()
    {
        var cat = new Catalogue();
        var z = Zip("~ TO SORT ~/Synty - POLYGON Xmas.zip",
            ("POLYGON_Xmas_Unity_2022_3.unitypackage", "pkg"), ("SourceFiles/FBX/Tree.fbx", "fbx"), ("Synty licence.txt", "Synty EULA"));
        var r = PackImporter.Analyse(z);
        Assert.Equal("POLYGON Xmas", r.Name);
        Assert.Equal("Synty", r.Vendor);
        Assert.Equal(EntryRole.Source, r.Entries.Single(e => e.Name == "Tree.fbx").Role);
        Assert.NotNull(r.Blocker);
        r.Source = SourceChoice.KeepInSourceFolder;
        Assert.Null(r.Blocker);
        var t = PackImporter.Targets(r, _paths).ToDictionary(x => x.Entry.Name, x => x.To);
        Assert.Equal("Unity Packages/Synty/POLYGON_Xmas_Unity_2022_3.unitypackage", t["POLYGON_Xmas_Unity_2022_3.unitypackage"]);
        Assert.Equal($"{r.Destination}/_Source/SourceFiles/FBX/Tree.fbx", t["Tree.fbx"]);
        r.Source = SourceChoice.Discard;
        Assert.DoesNotContain(PackImporter.Targets(r, _paths), x => x.Entry.Name == "Tree.fbx");
    }

    [Fact]
    public void Licence_links_set_pack_licence_after_scan_and_follow_moves()
    {
        var cat = new Catalogue
        {
            Assets = { new AssetRecord { Id = "3D/K/P/a.fbx", Path = "3D/K/P/a.fbx", Name = "a.fbx", PackKey = "3D/K/P", Kind = AssetKind.Model } },
            Packs = { new PackInfo { Key = "3D/K/P", Name = "P", Licence = "Unknown" } },
        };
        LicenceStore.Link(cat, "_Licenses/CC0.txt", "CC0 (public domain)", "Kenney", new[] { "3D/K/P/a.fbx" });
        cat.RenamePath("3D/K/P/a.fbx", "3D/K/P/Models/a.fbx");
        Assert.Equal("3D/K/P/Models/a.fbx", cat.LicenceLinks[0].Members[0]);
        Scanner.ApplyLicenceLinks(cat);
        Assert.Equal("CC0 (public domain)", cat.Packs[0].Licence);
        Assert.Equal("Kenney", cat.Packs[0].Vendor);
        Assert.Equal("_Licenses/CC0.txt", cat.Packs[0].LicenceFile);
    }
}

public class TidyLicenceTests
{
    [Fact]
    public void Tidy_up_moves_licences_to_one_folder_and_links_them()
    {
        var root = Path.Combine(Path.GetTempPath(), "al-tidy-" + Guid.NewGuid().ToString("N"));
        var paths = new LibraryPaths(root);
        try
        {
            void Make(string rel, string text) { var f = paths.Full(rel); Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, text); }
            Make("_Inbox/Doors/Door_01.wav", "RIFF");
            Make("_Inbox/Doors/License.txt", "Sonniss licence");
            Make("_Inbox/Doors/COPYING", "extensionless licence");
            var cat = new Scanner(root).Scan(null);
            var plan = OrganisePlanner.Plan(cat, paths);
            var lic = plan.Moves.Single(m => m.From.EndsWith("License.txt"));
            Assert.StartsWith("_Licenses/", plan.Moves.Single(m => m.From.EndsWith("COPYING")).To);
            Assert.StartsWith("_Licenses/", lic.To);
            OrganisePlanner.Apply(plan, cat, paths);
            Assert.True(File.Exists(paths.Full(lic.To)));
            var link = cat.LicenceLinks.Single(l => l.File == lic.To);
            var wav = plan.Moves.Single(m => m.From.EndsWith("Door_01.wav")).To;
            Assert.Equal(wav, link.Members.Single());
            var rescanned = new Scanner(root).Scan(cat);
            Assert.StartsWith("_Licenses/", rescanned.Packs.Single().LicenceFile);
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }
}
