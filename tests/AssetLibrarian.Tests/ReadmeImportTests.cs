using System.IO.Compression;
using AssetLibrarian.Core.Import;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using AssetLibrarian.Core.Scanning;
using Xunit;

namespace AssetLibrarian.Tests;

/// <summary>Readme findings flowing into the import review, the shipped licence texts and remembered author names.</summary>
public class ReadmeImportTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "al-rdm-" + Guid.NewGuid().ToString("N"));
    private readonly LibraryPaths _paths;
    public ReadmeImportTests() { Directory.CreateDirectory(_root); _paths = new LibraryPaths(_root); }
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private static string Readme => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", "chestwowstyle-readme.txt"));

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

    [Theory]
    [InlineData("CC0-1.0", "CC0 1.0 Universal")]
    [InlineData("CC-BY-3.0", "Attribution 3.0 Unported")]
    [InlineData("CC-BY-4.0", "Attribution 4.0 International")]
    [InlineData("CC-BY-SA-3.0", "Attribution-ShareAlike 3.0 Unported")]
    [InlineData("CC-BY-SA-4.0", "Attribution-ShareAlike 4.0 International")]
    [InlineData("MIT", "Permission is hereby granted, free of charge")]
    public void Official_licence_texts_ship_with_the_app(string id, string expect)
    {
        Assert.Contains(expect, LicenceStore.OfficialText(id));
        Assert.Contains(LicenceStore.Templates, t => t.Resource == id);
    }

    [Fact]
    public void Every_template_with_a_text_or_store_has_its_official_page()
    {
        foreach (var t in LicenceStore.Templates.Where(t => t.Resource != null || t.Vendor is "Synty" or "Unity Asset Store"))
            Assert.StartsWith("https://", t.Url);
        Assert.Equal("https://unity.com/legal/as-terms", LicenceStore.Template("Unity Asset Store EULA")!.Url);
    }

    [Fact]
    public void Shipped_licence_file_is_the_same_for_every_pack_so_it_is_stored_once()
    {
        var a = LicenceStore.BuildText("CC0 (public domain)", "Nobiax", null, "Chest", new DateTime(2026, 1, 1));
        var b = LicenceStore.BuildText("CC0 (public domain)", "Kenney", null, "Cars", new DateTime(2026, 2, 2));
        Assert.Equal(a, b);
        Assert.EndsWith(LicenceStore.OfficialText("CC0-1.0")!, a); // official text, unchanged
        Assert.Equal("CC0 (public domain)", PackDetector.ReadHeader(a).Licence);
    }

    [Fact]
    public void Store_licence_file_links_the_official_terms()
    {
        var t = LicenceStore.BuildText("Unity Asset Store EULA", "Unity Asset Store", "Order 123", "Tanks", DateTime.Now);
        Assert.Contains("Official terms: https://unity.com/legal/as-terms", t);
        Assert.Contains("Notes: Order 123", t);
    }

    [Fact]
    public void One_licence_file_shared_by_two_authors_keeps_each_authors_name()
    {
        var cat = new Catalogue();
        LicenceStore.Link(cat, "_Licenses/CC0.txt", "CC0 (public domain)", "Nobiax", new[] { "3D/Nobiax/Chest/a.fbx" });
        LicenceStore.Link(cat, "_Licenses/CC0.txt", "CC0 (public domain)", "Kenney", new[] { "3D/Kenney/Cars/b.fbx" });
        Assert.Equal(2, cat.LicenceLinks.Count);
    }

    [Fact]
    public void Readme_fills_author_licence_and_origin_but_licence_still_needs_the_tick()
    {
        var zip = Zip("in/ChestWoWStyle.zip", ("ChestWoWStyle/readme.txt", Readme), ("ChestWoWStyle/chest.obj", "v 0 0 0"));
        var r = PackImporter.Analyse(zip);
        Assert.Equal("yughues", r.Vendor); // named twice (OpenGameArt and ShareCG account), so it comes first
        Assert.Equal("CC0 (public domain)", r.Licence);
        Assert.False(r.LicenceConfirmed);
        Assert.NotNull(r.Blocker); // no licence file in the pack: the user must confirm
        Assert.Contains(r.Readme!.Authors, a => a.Name == "Nobiax");
        Assert.Equal("OpenGameArt", r.Origin);
        Assert.Contains(r.Tags, t => t.Equals("Author/yughues", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(r.Tags, t => t.Equals("Vendor/OpenGameArt", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Confirmed_readme_licence_stores_the_official_text_and_the_readme_as_proof()
    {
        var cat = new Catalogue();
        var zip = Zip("in/ChestWoWStyle.zip", ("ChestWoWStyle/readme.txt", Readme), ("ChestWoWStyle/chest.obj", "v 0 0 0"));
        var r = PackImporter.Analyse(zip);
        r.Vendor = "Nobiax"; // picked from the name chips
        r.LicenceConfirmed = true;
        var res = PackImporter.Apply(r, cat, _paths, DateTime.Now);
        Assert.Equal("OpenGameArt", res.Record.Origin);
        var lic = File.ReadAllText(_paths.Full(res.Record.LicenceFile!));
        Assert.EndsWith(LicenceStore.OfficialText("CC0-1.0")!, lic);
        var files = Directory.GetFiles(Path.Combine(_root, "_Licenses")).Select(Path.GetFileName).ToList();
        Assert.Contains("Nobiax - ChestWoWStyle - readme.txt", files);
        // The readme is also imported as a pack file (it was ticked), and the archive is untouched apart from the move.
        Assert.True(File.Exists(_paths.Full($"{r.Destination}/chest.obj")));

        var scanned = new Scanner(_root).Scan(cat);
        var pack = scanned.Packs.Single(p => p.Key == r.Destination);
        Assert.Equal("OpenGameArt", pack.Origin);
        Assert.Equal("Nobiax", pack.Vendor);
    }

    [Fact]
    public void A_name_chosen_once_wins_next_time()
    {
        var f = ReadmeScanner.Scan(new[] { ("readme.txt", Readme) });
        var learned = ReadmeScanner.AliasesFor(f, "yughues").ToDictionary(x => x.Alias, x => x.Chosen, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("yughues", learned["Nobiax"]);
        learned = ReadmeScanner.AliasesFor(f, "Nobiax").ToDictionary(x => x.Alias, x => x.Chosen, StringComparer.OrdinalIgnoreCase);

        var again = ReadmeScanner.Scan(new[] { ("readme.txt", Readme) });
        ReadmeScanner.ApplyAliases(again, learned);
        Assert.Equal("Nobiax", again.Authors[0].Name);
        Assert.Contains("yughues", again.Authors[0].Why);
        Assert.Contains(again.Authors, a => a.Name == "yughues"); // still offered
        Assert.Empty(ReadmeScanner.AliasesFor(f, "Someone Typed")); // a typed name links nothing
    }
}
