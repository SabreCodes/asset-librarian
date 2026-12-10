using System.IO.Compression;
using System.Text;
using AssetLibrarian.Core.Import;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using AssetLibrarian.Core.Scanning;
using Xunit;

namespace AssetLibrarian.Tests;

/// <summary>_Licenses keeps one copy of each licence: on import, and when tidying copies made by older versions.</summary>
public class LicenceDedupeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "al-lic-" + Guid.NewGuid().ToString("N"));
    private readonly LibraryPaths _paths;
    public LicenceDedupeTests() { Directory.CreateDirectory(_root); _paths = new LibraryPaths(_root); }
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private string LicDir => Path.Combine(_root, "_Licenses");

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

    /// <summary>The text older versions wrote: the same licence, but with the pack name and date in it.</summary>
    private static string OldText(string pack, string date) =>
        LicenceStore.BuildText("Synty EULA", "Synty", null, pack, DateTime.Now).Replace(
            "This file was made by Asset Librarian because a pack came without a licence file.",
            $"This file was made by Asset Librarian on {date} because \"{pack}\" came without a licence file.");

    private void WriteLicence(string name, string text) { Directory.CreateDirectory(LicDir); File.WriteAllText(Path.Combine(LicDir, name), text); }

    [Fact]
    public void Generated_licence_text_is_the_same_for_every_pack()
    {
        var a = LicenceStore.BuildText("Synty EULA", "Synty", null, "POLYGON Farm", new DateTime(2026, 1, 1));
        var b = LicenceStore.BuildText("Synty EULA", "Synty", null, "POLYGON Town", new DateTime(2026, 6, 2));
        Assert.Equal(a, b);
        Assert.DoesNotContain("POLYGON", a);
    }

    [Fact]
    public void Importing_many_packs_with_the_same_licence_keeps_one_file()
    {
        var cat = new Catalogue();
        var files = new List<string>();
        foreach (var n in new[] { "Farm", "Town", "City", "Knights" })
        {
            var r = PackImporter.Analyse(Zip($"in/{n}.zip", ($"{n}/{n}.fbx", "fbx")));
            r.Vendor = "Synty"; r.Licence = "Synty EULA"; r.LicenceConfirmed = true;
            files.Add(PackImporter.Apply(r, cat, _paths, DateTime.Now).Record.LicenceFile!);
        }
        Assert.Single(Directory.GetFiles(LicDir));
        Assert.Single(files.Distinct());
        Assert.Equal("_Licenses/Synty EULA licence.txt", files[0]);
        Assert.Equal(4, cat.LicenceLinks.Sum(l => l.Members.Count(m => m.EndsWith(".fbx"))));
    }

    [Fact]
    public void Import_reuses_a_copy_an_older_version_wrote()
    {
        var old = OldText("POLYGON Farm", "2026-11-01");
        Assert.Contains("on 2026-11-01 because \"POLYGON Farm\"", old);
        WriteLicence("Synty EULA licence.txt", old.Replace("\r\n", "\n").Replace("\n", "\r\n")); // Windows line endings, whatever this machine uses
        var path = LicenceStore.Store(_paths, Encoding.UTF8.GetBytes(LicenceStore.BuildText("Synty EULA", "Synty", null, "Town", DateTime.Now)), "Synty EULA licence.txt");
        Assert.Equal("_Licenses/Synty EULA licence.txt", path);
        Assert.Single(Directory.GetFiles(LicDir));
    }

    [Fact]
    public void Different_wording_is_never_treated_as_the_same_licence()
    {
        WriteLicence("A licence.txt", "Free for any use.\n");
        var b = LicenceStore.Store(_paths, Encoding.UTF8.GetBytes("Free for non-commercial use.\n"), "A licence.txt");
        Assert.Equal("_Licenses/A licence (2).txt", b);
        // Notes you wrote are part of the licence file, so different notes stay apart too.
        var n1 = LicenceStore.BuildText("Synty EULA", "Synty", "Order 1", "Farm", DateTime.Now);
        var n2 = LicenceStore.BuildText("Synty EULA", "Synty", "Order 2", "Farm", DateTime.Now);
        Assert.NotEqual(LicenceStore.ContentKey(Encoding.UTF8.GetBytes(n1), "x.txt"), LicenceStore.ContentKey(Encoding.UTF8.GetBytes(n2), "x.txt"));
        // The "made by" line is only ignored in files the app wrote, never in a seller's own file.
        var s1 = "Seller licence\nThis file was made by Asset Librarian because a pack came without a licence file.\n";
        Assert.NotEqual(LicenceStore.ContentKey(Encoding.UTF8.GetBytes(s1), "x.txt"), LicenceStore.ContentKey(Encoding.UTF8.GetBytes("Seller licence\n"), "x.txt"));
    }

    [Fact]
    public void Line_endings_and_trailing_spaces_dont_make_a_new_copy_but_bytes_that_arent_text_must_match_exactly()
    {
        Assert.Equal(LicenceStore.ContentKey(Encoding.UTF8.GetBytes("﻿Line one  \r\nLine two\r\n"), "l.txt"),
                     LicenceStore.ContentKey(Encoding.UTF8.GetBytes("Line one\nLine two"), "l.txt"));
        // Two different non-UTF-8 texts (e.g. Latin-1 é vs è) must not collapse into one.
        Assert.NotEqual(LicenceStore.ContentKey(new byte[] { 0x41, 0xE9 }, "l.txt"), LicenceStore.ContentKey(new byte[] { 0x41, 0xE8 }, "l.txt"));
        // PDFs are compared byte for byte.
        Assert.NotEqual(LicenceStore.ContentKey(Encoding.UTF8.GetBytes("a\r\n"), "l.pdf"), LicenceStore.ContentKey(Encoding.UTF8.GetBytes("a\n"), "l.pdf"));
    }

    /// <summary>A library the way older versions left it: one Synty licence copy per pack, plus one unrelated licence.</summary>
    private Catalogue OldLibrary(int packs)
    {
        var cat = new Catalogue();
        for (int i = 1; i <= packs; i++)
        {
            var name = i == 1 ? "Synty EULA licence.txt" : $"Synty EULA licence ({i}).txt";
            WriteLicence(name, OldText($"Pack {i}", $"2026-11-{i:00}"));
            var member = $"3D/Synty/Pack {i}/Model.fbx";
            LicenceStore.Link(cat, "_Licenses/" + name, "Synty EULA", "Synty", new[] { member });
            cat.Imported.Add(new ImportedPack { Name = $"Pack {i}", Vendor = "Synty", Licence = "Synty EULA", LicenceFile = "_Licenses/" + name, Files = { member } });
            cat.Assets.Add(new AssetRecord { Path = member, PackKey = $"3D/Synty/Pack {i}", Kind = AssetKind.Model });
            cat.Packs.Add(new PackInfo { Key = $"3D/Synty/Pack {i}", Name = $"Pack {i}", Vendor = "Synty", Licence = "Synty EULA" });
        }
        WriteLicence("Kenney - Cars - License.txt", "CC0, Kenney\n");
        Scanner.ApplyLicenceLinks(cat);
        return cat;
    }

    [Fact]
    public void Check_lists_the_duplicates_and_changes_nothing()
    {
        var cat = OldLibrary(5);
        var before = Directory.GetFiles(LicDir).Length;
        var plan = LicenceDedupe.Plan(cat, _paths);
        var d = Assert.Single(plan);
        Assert.Equal("_Licenses/Synty EULA licence.txt", d.Keep);
        Assert.Equal(4, d.Extras.Count);
        Assert.Equal(5, d.Packs);
        Assert.Equal(before, Directory.GetFiles(LicDir).Length);
        Assert.False(File.Exists(_paths.JournalFile));
    }

    [Fact]
    public void Clean_up_moves_extra_copies_to_ToDelete_and_points_every_pack_at_one()
    {
        var cat = OldLibrary(5);
        var r = LicenceDedupe.Apply(LicenceDedupe.Plan(cat, _paths), cat, _paths, DateTime.Now);

        Assert.Equal(4, r.Moved);
        Assert.Empty(r.Problems);
        Assert.Equal(new[] { "Kenney - Cars - License.txt", "Synty EULA licence.txt" }, Directory.GetFiles(LicDir).Select(Path.GetFileName).Order());
        Assert.Equal(4, Directory.GetFiles(Path.Combine(_root, "_ToDelete", "Duplicate licences")).Length); // moved, not deleted
        Assert.All(cat.Imported, i => Assert.Equal("_Licenses/Synty EULA licence.txt", i.LicenceFile));
        Assert.All(cat.Packs, p => Assert.Equal("_Licenses/Synty EULA licence.txt", p.LicenceFile));
        var link = Assert.Single(cat.LicenceLinks);
        Assert.Equal(5, link.Members.Count);
        // The moves show on the Delete list, so Put back / Delete permanently work as for any other delete.
        Assert.Equal(4, Assert.Single(LibraryDelete.Bins(_paths)).Files);
    }

    [Fact]
    public void Undo_puts_the_copies_back_and_the_packs_point_at_them_again()
    {
        var cat = OldLibrary(3);
        var r = LicenceDedupe.Apply(LicenceDedupe.Plan(cat, _paths), cat, _paths, DateTime.Now);
        var fails = new FileOps(_paths).Undo(r.Batch, cat);

        Assert.Empty(fails);
        Assert.Equal(4, Directory.GetFiles(LicDir).Length);
        Assert.False(Directory.Exists(Path.Combine(_root, "_ToDelete", "Duplicate licences")));
        for (int i = 1; i <= 3; i++)
        {
            var name = i == 1 ? "_Licenses/Synty EULA licence.txt" : $"_Licenses/Synty EULA licence ({i}).txt";
            Assert.Equal(name, cat.Imported[i - 1].LicenceFile);
            Assert.Equal(name, cat.Packs[i - 1].LicenceFile);
            Assert.Contains(cat.LicenceLinks, l => l.File == name && l.Members.SequenceEqual(new[] { $"3D/Synty/Pack {i}/Model.fbx" }));
        }
        Assert.Equal(3, cat.LicenceLinks.Count);
    }

    [Fact]
    public void Clean_up_never_overwrites_a_file_already_in_ToDelete()
    {
        var cat = OldLibrary(2);
        var bin = Path.Combine(_root, "_ToDelete", "Duplicate licences");
        Directory.CreateDirectory(bin);
        File.WriteAllText(Path.Combine(bin, "Synty EULA licence (2).txt"), "something else");

        var r = LicenceDedupe.Apply(LicenceDedupe.Plan(cat, _paths), cat, _paths, DateTime.Now);

        Assert.Equal(1, r.Moved);
        Assert.Equal("something else", File.ReadAllText(Path.Combine(bin, "Synty EULA licence (2).txt")));
        Assert.True(File.Exists(Path.Combine(bin, "Synty EULA licence (2) (2).txt")));
    }

    [Fact]
    public void Clean_up_skips_a_copy_that_changed_after_the_check()
    {
        var cat = OldLibrary(2);
        var plan = LicenceDedupe.Plan(cat, _paths);
        File.AppendAllText(Path.Combine(LicDir, "Synty EULA licence (2).txt"), "Extra line you added.\n");

        var r = LicenceDedupe.Apply(plan, cat, _paths, DateTime.Now);

        Assert.Equal(0, r.Moved);
        Assert.Single(r.Problems);
        Assert.True(File.Exists(Path.Combine(LicDir, "Synty EULA licence (2).txt")));
        Assert.Equal("_Licenses/Synty EULA licence (2).txt", cat.Imported[1].LicenceFile);
    }

    [Fact]
    public void Undo_never_links_packs_to_a_different_file_now_at_the_old_path()
    {
        var cat = OldLibrary(2);
        var r = LicenceDedupe.Apply(LicenceDedupe.Plan(cat, _paths), cat, _paths, DateTime.Now);
        WriteLicence("Synty EULA licence (2).txt", "A different licence that arrived later.\n");

        var fails = new FileOps(_paths).Undo(r.Batch, cat);

        Assert.Single(fails); // the copy can't go back: something else is there now
        Assert.True(File.Exists(Path.Combine(_root, "_ToDelete", "Duplicate licences", "Synty EULA licence (2).txt")));
        Assert.All(cat.Imported, i => Assert.Equal("_Licenses/Synty EULA licence.txt", i.LicenceFile));
        Assert.DoesNotContain(cat.LicenceLinks, l => l.File == "_Licenses/Synty EULA licence (2).txt");
    }
}
