using System.IO.Compression;
using AssetLibrarian.Core.Import;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using AssetLibrarian.Core.Scanning;
using Xunit;

namespace AssetLibrarian.Tests;

/// <summary>Packs imported before: spotting them, Overwrite (old pack to _ToDelete, undoable) and Make a copy.</summary>
public class AlreadyImportedTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "al-dup-" + Guid.NewGuid().ToString("N"));
    private readonly string _downloads;
    private readonly LibraryPaths _paths;
    public AlreadyImportedTests()
    {
        Directory.CreateDirectory(_root);
        _downloads = Path.Combine(Path.GetTempPath(), "al-dup-dl-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_downloads);
        _paths = new LibraryPaths(_root);
    }
    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
        try { Directory.Delete(_downloads, true); } catch (IOException) { }
    }

    private string Zip(string name, params (string Path, string Text)[] files)
    {
        var full = Path.Combine(_downloads, name);
        if (File.Exists(full)) File.Delete(full); // the test's own download folder
        using var z = ZipFile.Open(full, ZipArchiveMode.Create);
        foreach (var (p, t) in files)
        {
            using var w = new StreamWriter(z.CreateEntry(p).Open());
            w.Write(t);
        }
        return full;
    }

    private string RocksZip() => Zip("Rocks.zip", ("Rocks/Rock.fbx", "fbx v1"), ("Rocks/Moss.png", "png"), ("Rocks/License.txt", "Seller licence text"));

    /// <summary>Imports a pack the way the review does (licence file ticked), then rescans like the app.</summary>
    private Catalogue Import(Catalogue cat, string zip, Action<PackReview>? change = null)
    {
        var r = PackImporter.Analyse(zip);
        r.Vendor = "Nobiax";
        change?.Invoke(r);
        PackImporter.Apply(r, cat, _paths, DateTime.Now);
        return new Scanner(_root).Scan(cat);
    }

    [Fact]
    public void Same_file_name_and_size_is_spotted()
    {
        var cat = Import(new Catalogue(), RocksZip());
        var again = PackImporter.Analyse(RocksZip());
        again.Name = "Something else"; again.Vendor = "Someone else";
        var m = AlreadyImported.Find(again, cat, _paths);
        Assert.NotNull(m);
        Assert.Contains("Same file", m!.Reason);
        Assert.Equal("Rocks", m.Earlier.Name);
    }

    [Fact]
    public void Same_author_and_name_is_spotted_even_from_a_different_file()
    {
        var cat = Import(new Catalogue(), RocksZip());
        var other = PackImporter.Analyse(Zip("Rocks v2.zip", ("Rocks/Rock.fbx", "a different, bigger fbx"), ("Rocks/Boulder.fbx", "fbx")));
        other.Name = "rocks"; other.Vendor = "NOBIAX";
        var m = AlreadyImported.Find(other, cat, _paths);
        Assert.NotNull(m);
        Assert.Contains("Same author and name", m!.Reason);

        other.Vendor = "Kenney"; // same name, someone else's pack
        Assert.Null(AlreadyImported.Find(other, cat, _paths));
    }

    [Fact]
    public void A_pack_already_moved_to_ToDelete_does_not_count()
    {
        var cat = Import(new Catalogue(), RocksZip());
        var pack = cat.Packs.Single(p => p.Name == "Rocks");
        LibraryDelete.Move(LibraryDelete.PlanPack(pack, cat), cat, _paths, DateTime.Now);
        Assert.Null(AlreadyImported.Find(PackImporter.Analyse(RocksZip()), cat, _paths));
    }

    [Fact]
    public void Files_added_to_a_pack_on_purpose_are_not_a_duplicate()
    {
        var cat = Import(new Catalogue(), RocksZip());
        var r = PackImporter.Analyse(RocksZip());
        r.ExistingPackId = cat.Imported[0].Id;
        Assert.Null(AlreadyImported.Find(r, cat, _paths));
    }

    [Fact]
    public void Prefill_copies_author_tags_and_licence_but_never_confirms_it()
    {
        var cat = Import(new Catalogue(), RocksZip(), r => { r.Tags.Add("Nature"); r.Origin = "itch.io"; });
        var earlier = cat.Imported.Single();
        var next = PackImporter.Analyse(Zip("Rocks again.zip", ("Rocks/Rock.fbx", "fbx v2")));
        Assert.Equal("Unknown", next.Vendor);
        AlreadyImported.Prefill(next, earlier, _paths);
        Assert.Equal("Nobiax", next.Vendor);
        Assert.Equal("itch.io", next.Origin);
        Assert.Contains("Nature", next.Tags);
        Assert.Equal("Seller licence text", System.Text.Encoding.UTF8.GetString(next.CopiedLicence!));
        Assert.Equal("License.txt", next.CopiedLicenceName);
        Assert.False(next.LicenceConfirmed);
        Assert.True(BatchSettings.NeedsLicenceTick(next));
        Assert.NotNull(next.Blocker); // still needs the licence tick
        next.LicenceConfirmed = true;
        Assert.Null(next.Blocker);
    }

    [Fact]
    public void Prefill_keeps_the_new_packs_own_licence_file()
    {
        var cat = Import(new Catalogue(), RocksZip());
        var next = PackImporter.Analyse(Zip("Rocks again.zip", ("Rocks/Rock.fbx", "fbx v2"), ("Rocks/LICENSE.txt", "New licence")));
        Assert.True(BatchSettings.HasOwnLicence(next));
        AlreadyImported.Prefill(next, cat.Imported.Single(), _paths);
        Assert.Null(next.CopiedLicence);
        Assert.Null(next.LicenceCopiedFrom);
    }

    [Fact]
    public void Overwrite_moves_the_old_pack_to_ToDelete_and_undo_brings_it_back()
    {
        var cat = Import(new Catalogue(), RocksZip());
        var earlier = cat.Imported.Single();
        Assert.True(File.Exists(_paths.Full("3D/Nobiax/Rocks/Rock.fbx")));
        var oldFiles = earlier.Files.ToList();

        var next = PackImporter.Analyse(Zip("Rocks.zip", ("Rocks/Rock.fbx", "fbx v2 is longer"), ("Rocks/License.txt", "Seller licence text")));
        next.Vendor = "Nobiax";
        Assert.NotNull(AlreadyImported.Find(next, cat, _paths));
        next.ReplacePackId = earlier.Id;
        var res = PackImporter.Apply(next, cat, _paths, new DateTime(2026, 12, 13, 18, 0, 0));
        Assert.Empty(res.Problems);
        Assert.Equal(oldFiles.Count, res.Replaced);

        // The new pack is in the old pack's place, not in "Rocks (2)".
        Assert.Equal("fbx v2 is longer", File.ReadAllText(_paths.Full("3D/Nobiax/Rocks/Rock.fbx")));
        Assert.False(Directory.Exists(_paths.Full("3D/Nobiax/Rocks (2)")));
        Assert.False(File.Exists(_paths.Full("3D/Nobiax/Rocks/Moss.png")));
        // The old one is in _ToDelete, never deleted.
        Assert.Equal("fbx v1", File.ReadAllText(_paths.Full("_ToDelete/Deleted 2026-12-13 18-00-00/3D/Nobiax/Rocks/Rock.fbx")));
        Assert.True(File.Exists(_paths.Full("_ToDelete/Deleted 2026-12-13 18-00-00/3D/Nobiax/Rocks/Moss.png")));
        Assert.All(earlier.Files, f => Assert.StartsWith("_ToDelete/", f)); // the old record followed its files
        var bin = Assert.Single(LibraryDelete.Bins(_paths));
        Assert.StartsWith("Replaced by a new import of Rocks", bin.Label);
        Assert.Equal(2, bin.Files);
        // The old pack no longer counts as in the library.
        Assert.False(AlreadyImported.StillInLibrary(earlier, _paths));

        // Put back: files that don't clash come back; the clashing one is reported, never forced over the new one.
        var fails = new FileOps(_paths).Undo(bin.Batch, cat);
        Assert.True(File.Exists(_paths.Full("3D/Nobiax/Rocks/Moss.png")));
        var clash = Assert.Single(fails);
        Assert.EndsWith("Rock.fbx", clash.To);
        Assert.Equal("fbx v2 is longer", File.ReadAllText(_paths.Full("3D/Nobiax/Rocks/Rock.fbx")));
        Assert.True(File.Exists(_paths.Full("_ToDelete/Deleted 2026-12-13 18-00-00/3D/Nobiax/Rocks/Rock.fbx")));
    }

    [Fact]
    public void Overwrite_then_deleting_the_new_pack_lets_undo_put_the_old_one_fully_back()
    {
        var cat = Import(new Catalogue(), RocksZip());
        var earlier = cat.Imported.Single();
        var next = PackImporter.Analyse(Zip("Rocks.zip", ("Rocks/Rock.fbx", "fbx v2 is longer"), ("Rocks/License.txt", "Seller licence text")));
        next.Vendor = "Nobiax"; next.ReplacePackId = earlier.Id;
        PackImporter.Apply(next, cat, _paths, new DateTime(2026, 12, 13, 18, 0, 0));
        var replaceBatch = LibraryDelete.Bins(_paths).Single().Batch;
        cat = new Scanner(_root).Scan(cat);

        // Delete the new pack (Packs page), then Put back the replaced one.
        var newPack = cat.Packs.Single(p => p.Key == "3D/Nobiax/Rocks");
        LibraryDelete.Move(LibraryDelete.PlanPack(newPack, cat), cat, _paths, new DateTime(2026, 12, 13, 18, 5, 0));
        Assert.Empty(new FileOps(_paths).Undo(replaceBatch, cat));
        Assert.Equal("fbx v1", File.ReadAllText(_paths.Full("3D/Nobiax/Rocks/Rock.fbx")));
        Assert.True(File.Exists(_paths.Full("3D/Nobiax/Rocks/Moss.png")));
        Assert.True(AlreadyImported.StillInLibrary(earlier, _paths));
    }

    [Fact]
    public void Overwrite_from_the_old_packs_own_kept_archive_still_imports()
    {
        var cat = Import(new Catalogue(), RocksZip(), r => r.KeepArchive = true);
        var earlier = cat.Imported.Single();
        Assert.NotNull(earlier.KeptArchive);
        var archive = _paths.Full(earlier.KeptArchive!);
        Assert.True(File.Exists(archive));

        var again = PackImporter.Analyse(archive);
        again.Vendor = "Nobiax"; again.ReplacePackId = earlier.Id;
        var plan = AlreadyImported.PlanReplace(earlier, cat, _paths, archive);
        Assert.DoesNotContain(earlier.KeptArchive, plan.Files); // the archive being read isn't moved away first
        var res = PackImporter.Apply(again, cat, _paths, new DateTime(2026, 12, 13, 18, 0, 0));
        Assert.Empty(res.Problems);
        Assert.True(res.Written > 0);
        Assert.Equal("fbx v1", File.ReadAllText(_paths.Full("3D/Nobiax/Rocks/Rock.fbx")));
        Assert.True(File.Exists(_paths.Full("_ToDelete/Deleted 2026-12-13 18-00-00/3D/Nobiax/Rocks/Rock.fbx")));
    }

    [Fact]
    public void Overwrite_with_single_files_picked_from_the_old_pack_still_imports()
    {
        var cat = Import(new Catalogue(), RocksZip());
        var earlier = cat.Imported.Single();
        var picked = _paths.Full("3D/Nobiax/Rocks/Rock.fbx");
        var r = PackImporter.Analyse(LooseFiles.Create("Rocks", new[] { picked }, Path.Combine(_downloads, "scratch")));
        r.Name = "Rocks"; r.Vendor = "Nobiax";
        Assert.NotNull(AlreadyImported.Find(r, cat, _paths));
        r.Licence = "CC0 (public domain)"; r.LicenceConfirmed = true;
        r.ReplacePackId = earlier.Id;
        var res = PackImporter.Apply(r, cat, _paths, new DateTime(2026, 12, 13, 18, 0, 0));
        Assert.Equal(1, res.Written); // the picked file was still there to copy
        var copy = res.Record.Files.Single(f => f.EndsWith("Rock.fbx"));
        Assert.Equal("fbx v1", File.ReadAllText(_paths.Full(copy)));
        Assert.True(File.Exists(_paths.Full("_ToDelete/Deleted 2026-12-13 18-00-00/3D/Nobiax/Rocks/Moss.png"))); // the rest of the old pack
    }

    [Fact]
    public void Make_a_copy_keeps_the_old_pack_and_imports_into_a_numbered_folder()
    {
        var cat = Import(new Catalogue(), RocksZip());
        var earlier = cat.Imported.Single();
        var next = PackImporter.Analyse(RocksZip());
        AlreadyImported.Prefill(next, earlier, _paths);
        PackImporter.Apply(next, cat, _paths, DateTime.Now);
        Assert.Equal("fbx v1", File.ReadAllText(_paths.Full("3D/Nobiax/Rocks/Rock.fbx")));
        Assert.True(File.Exists(_paths.Full("3D/Nobiax/Rocks (2)/Rock.fbx")));
        Assert.Empty(LibraryDelete.Bins(_paths)); // nothing moved
    }

    // ---------- Tools > Duplicate packs (copies already in the library) ----------

    private Catalogue TwoCopies()
    {
        var cat = Import(new Catalogue(), RocksZip());
        return Import(cat, RocksZip()); // the old behaviour: a second copy in "Rocks (2)"
    }

    [Fact]
    public void Copies_already_in_the_library_are_found_oldest_first()
    {
        var cat = TwoCopies();
        Assert.True(File.Exists(_paths.Full("3D/Nobiax/Rocks (2)/Rock.fbx")));
        var set = Assert.Single(AlreadyImported.FindSets(cat, _paths));
        Assert.Equal(2, set.Packs.Count);
        Assert.Equal("3D/Nobiax/Rocks", AlreadyImported.FolderOf(set.Packs[0]));
        Assert.Equal("3D/Nobiax/Rocks (2)", AlreadyImported.FolderOf(set.Packs[1]));
        Assert.Contains("Same file", set.Reason);
    }

    [Fact]
    public void Removing_ticked_copies_moves_them_in_one_batch_and_put_back_restores()
    {
        var cat = TwoCopies();
        var sets = AlreadyImported.FindSets(cat, _paths);
        var copy = sets[0].Packs[1];
        var (packs, moved, problems, batch) = AlreadyImported.RemoveCopies(sets, new HashSet<string> { copy.Id }, cat, _paths, new DateTime(2026, 12, 13, 19, 0, 0));
        Assert.Empty(problems);
        Assert.Equal(1, packs);
        Assert.True(moved >= 2);
        Assert.False(Directory.Exists(_paths.Full("3D/Nobiax/Rocks (2)")));
        Assert.True(File.Exists(_paths.Full("3D/Nobiax/Rocks/Rock.fbx"))); // the kept one is untouched
        Assert.True(File.Exists(_paths.Full("_ToDelete/Deleted 2026-12-13 19-00-00/3D/Nobiax/Rocks (2)/Rock.fbx")));
        Assert.Empty(AlreadyImported.FindSets(cat, _paths));
        var bin = Assert.Single(LibraryDelete.Bins(_paths));
        Assert.Equal(batch, bin.Batch);

        Assert.Empty(new FileOps(_paths).Undo(batch!, cat));
        Assert.True(File.Exists(_paths.Full("3D/Nobiax/Rocks (2)/Rock.fbx")));
        Assert.Single(AlreadyImported.FindSets(cat, _paths));
    }

    [Fact]
    public void A_set_always_keeps_one_pack()
    {
        var cat = TwoCopies();
        var sets = AlreadyImported.FindSets(cat, _paths);
        var all = sets[0].Packs.Select(p => p.Id).ToHashSet();
        var (packs, moved, problems, batch) = AlreadyImported.RemoveCopies(sets, all, cat, _paths, DateTime.Now);
        Assert.Equal(0, packs); Assert.Equal(0, moved); Assert.Null(batch);
        Assert.Single(problems);
        Assert.True(File.Exists(_paths.Full("3D/Nobiax/Rocks/Rock.fbx")));
        Assert.True(File.Exists(_paths.Full("3D/Nobiax/Rocks (2)/Rock.fbx")));
    }

    [Fact]
    public void Files_added_to_the_same_pack_later_are_not_a_duplicate()
    {
        var cat = Import(new Catalogue(), RocksZip());
        var earlier = cat.Imported.Single();
        var r = PackImporter.Analyse(LooseFiles.Create("Rocks", new[] { Path.Combine(_downloads, "Extra.png") }.Select(f => { File.WriteAllText(f, "png"); return f; }).ToList(), Path.Combine(_downloads, "scratch")));
        Assert.True(LooseFiles.UseExistingPack(r, earlier, _paths));
        r.Licence = "CC0 (public domain)"; r.LicenceConfirmed = true;
        PackImporter.Apply(r, cat, _paths, DateTime.Now);
        Assert.Empty(AlreadyImported.FindSets(cat, _paths));
    }
}
