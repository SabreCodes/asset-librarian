using System.IO.Compression;
using AssetLibrarian.Core.Import;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using AssetLibrarian.Core.Scanning;
using Xunit;

namespace AssetLibrarian.Tests;

/// <summary>"Use these settings for other packs": copying settings between packs in one import, and importing them all.</summary>
public class BatchImportTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "al-batch-" + Guid.NewGuid().ToString("N"));
    private readonly LibraryPaths _paths;
    public BatchImportTests() { Directory.CreateDirectory(_root); _paths = new LibraryPaths(_root); }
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

    private static readonly SharedSetting[] All = Enum.GetValues<SharedSetting>();

    [Fact]
    public void Copied_licence_file_is_never_confirmed_for_you()
    {
        var a = PackImporter.Analyse(Zip("in/Rocks.zip", ("Rocks/Rock.fbx", "fbx"), ("Rocks/License.txt", "Some seller's licence text")));
        var b = PackImporter.Analyse(Zip("in/Trees.zip", ("Trees/Tree.fbx", "fbx")));
        a.Vendor = "Nobiax";
        Assert.NotNull(b.Blocker);

        var notes = BatchSettings.Apply(a, b, new[] { SharedSetting.Licence });
        Assert.Empty(notes);
        Assert.Equal("Some seller's licence text", System.Text.Encoding.UTF8.GetString(b.CopiedLicence!));
        Assert.Equal("License.txt", b.CopiedLicenceName);
        Assert.Equal(a.Name, b.LicenceCopiedFrom);
        Assert.False(b.LicenceConfirmed);
        Assert.True(BatchSettings.NeedsLicenceTick(b));
        Assert.NotNull(b.Blocker); // still blocked: the copy needs its tick

        b.LicenceConfirmed = true;
        Assert.Null(b.Blocker);
    }

    [Fact]
    public void Copied_template_licence_keeps_label_and_notes_but_needs_a_tick()
    {
        var a = PackImporter.Analyse(Zip("in/A.zip", ("A/Car.fbx", "fbx")));
        a.Licence = "Synty EULA"; a.LicenceNotes = "Bought 2026"; a.LicenceConfirmed = true;
        var b = PackImporter.Analyse(Zip("in/B.zip", ("B/Bus.fbx", "fbx")));
        BatchSettings.Apply(a, b, new[] { SharedSetting.Licence });
        Assert.Equal("Synty EULA", b.Licence);
        Assert.Equal("Bought 2026", b.LicenceNotes);
        Assert.Null(b.CopiedLicence);
        Assert.False(b.LicenceConfirmed);
        Assert.NotNull(b.Blocker);
        var (ok, left) = BatchSettings.ConfirmCopied(new[] { b });
        Assert.Equal((1, 0), (ok, left));
        Assert.Null(b.Blocker);
    }

    [Fact]
    public void Own_licence_file_wins_over_a_copied_one()
    {
        var a = PackImporter.Analyse(Zip("in/A.zip", ("A/Car.fbx", "fbx")));
        a.Licence = "CC0 (public domain)"; a.LicenceConfirmed = true;
        var b = PackImporter.Analyse(Zip("in/B.zip", ("B/Bus.fbx", "fbx"), ("B/LICENSE.txt", "MIT License, Copyright someone")));
        var before = b.Licence;
        var notes = BatchSettings.Apply(a, b, new[] { SharedSetting.Licence });
        Assert.Single(notes);
        Assert.Contains("own licence file", notes[0]);
        Assert.Equal(before, b.Licence);
        Assert.Null(b.LicenceCopiedFrom);
        Assert.False(BatchSettings.NeedsLicenceTick(b));
    }

    [Fact]
    public void Restricted_terms_are_left_for_their_own_tick()
    {
        var a = PackImporter.Analyse(Zip("in/A.zip", ("A/Car.fbx", "fbx"), ("A/License.txt", "Free for personal use only.")));
        var b = PackImporter.Analyse(Zip("in/B.zip", ("B/Bus.fbx", "fbx")));
        var c = PackImporter.Analyse(Zip("in/C.zip", ("C/Van.fbx", "fbx"), ("C/readme.txt", "Licence: CC BY-NC 4.0")));
        var d = PackImporter.Analyse(Zip("in/D.zip", ("D/Cab.fbx", "fbx")));
        var src = PackImporter.Analyse(Zip("in/S.zip", ("S/Bike.fbx", "fbx")));
        src.Licence = "CC0 (public domain)"; src.LicenceConfirmed = true;

        BatchSettings.Apply(a, b, new[] { SharedSetting.Licence });   // copied text says personal use only
        BatchSettings.Apply(src, c, new[] { SharedSetting.Licence }); // its own readme says NC
        BatchSettings.Apply(src, d, new[] { SharedSetting.Licence }); // fine
        Assert.NotNull(BatchSettings.Warning(b));
        Assert.NotNull(BatchSettings.Warning(c));
        Assert.Null(BatchSettings.Warning(d));

        var (ok, left) = BatchSettings.ConfirmCopied(new[] { b, c, d });
        Assert.Equal(1, ok);
        Assert.Equal(2, left);
        Assert.False(b.LicenceConfirmed);
        Assert.False(c.LicenceConfirmed);
        Assert.True(d.LicenceConfirmed);
    }

    [Fact]
    public void Author_came_from_type_and_tags_copy_and_credit_tags_follow()
    {
        var a = PackImporter.Analyse(Zip("in/A.zip", ("A/Car.fbx", "fbx")));
        a.Vendor = "Quaternius"; a.Origin = "itch.io"; a.Domain = "3D";
        a.SuggestedTags = new() { "Vehicle/Car" }; // what the app suggested for this pack: describes it, not the others
        a.Tags = Tags.WithCredits(new[] { "Vehicle/Car", "Style/Low poly" }, a.Vendor, a.Origin);
        var b = PackImporter.Analyse(Zip("in/B.zip", ("B/Bus.fbx", "fbx")));
        b.Name = "Buses"; b.Tags = new() { "Vehicle/Bus", "Author/Someone else" };

        BatchSettings.Apply(a, b, All);
        Assert.Equal("Buses", b.Name); // never copied
        Assert.Equal("Quaternius", b.Vendor);
        Assert.Equal("itch.io", b.Origin);
        Assert.Equal("3D", b.Domain);
        Assert.Contains("Vehicle/Bus", b.Tags);   // its own tags stay
        Assert.Contains("Style/Low poly", b.Tags);
        Assert.DoesNotContain("Vehicle/Car", b.Tags);
        Assert.Contains("Author/Quaternius", b.Tags);
        Assert.Contains("Vendor/Itch.io", b.Tags);
        Assert.DoesNotContain("Author/Someone else", b.Tags);
        Assert.Equal("3D/Quaternius/Buses", b.Destination);
    }

    [Fact]
    public void Only_ticked_settings_are_copied()
    {
        var a = PackImporter.Analyse(Zip("in/A.zip", ("A/Car.fbx", "fbx")));
        a.Vendor = "Kenney"; a.Domain = "3D"; a.KeepArchive = true;
        var b = PackImporter.Analyse(Zip("in/B.zip", ("B/Bus.fbx", "fbx")));
        var vendor = b.Vendor; var domain = b.Domain;
        BatchSettings.Apply(a, b, new[] { SharedSetting.KeepOriginal });
        Assert.True(b.KeepArchive);
        Assert.Equal(vendor, b.Vendor);
        Assert.Equal(domain, b.Domain);
    }

    [Fact]
    public void Source_choice_only_applies_to_packs_with_a_package_and_source_files()
    {
        var a = PackImporter.Analyse(Zip("in/A.zip", ("A/A.unitypackage", "pkg"), ("A/SourceFiles/Car.fbx", "fbx")));
        Assert.True(a.HasSource && a.HasUnityPackage);
        a.Source = SourceChoice.Discard;
        var b = PackImporter.Analyse(Zip("in/B.zip", ("B/B.unitypackage", "pkg"), ("B/SourceFiles/Bus.fbx", "fbx")));
        var c = PackImporter.Analyse(Zip("in/C.zip", ("C/Van.fbx", "fbx")));
        BatchSettings.Apply(a, b, new[] { SharedSetting.SourceFiles });
        BatchSettings.Apply(a, c, new[] { SharedSetting.SourceFiles });
        Assert.Equal(SourceChoice.Discard, b.Source);
        Assert.Equal(SourceChoice.NotAsked, c.Source);
    }

    [Fact]
    public void Format_choice_unticks_other_formats_where_the_pack_has_them()
    {
        var a = PackImporter.Analyse(Zip("in/A.zip", ("A/Car.fbx", "fbx"), ("A/Car.obj", "obj")));
        FormatChoice.KeepOnly(a.Entries, ".fbx"); a.OnlyFormat = ".fbx";
        var b = PackImporter.Analyse(Zip("in/B.zip", ("B/Bus.fbx", "fbx"), ("B/Bus.obj", "obj"), ("B/Bus.mtl", "mtl")));
        BatchSettings.Apply(a, b, new[] { SharedSetting.Format });
        Assert.True(b.Entries.Single(e => e.Name == "Bus.fbx").Include);
        Assert.False(b.Entries.Single(e => e.Name == "Bus.obj").Include);
        Assert.False(b.Entries.Single(e => e.Name == "Bus.mtl").Include);
    }

    [Fact]
    public void Importing_a_batch_stores_a_copied_licence_once_and_moves_archives_as_chosen()
    {
        var cat = new Catalogue();
        var a = PackImporter.Analyse(Zip("~ TO SORT ~/Pack A.zip", ("A/Rock.fbx", "fbx"), ("A/License.txt", "Seller licence v1")));
        var b = PackImporter.Analyse(Zip("~ TO SORT ~/Pack B.zip", ("B/Tree.fbx", "fbx")));
        var c = PackImporter.Analyse(Zip("~ TO SORT ~/Pack C.zip", ("C/Bush.fbx", "fbx")));
        a.Vendor = "Seller"; a.KeepArchive = true;
        foreach (var t in new[] { b, c }) BatchSettings.Apply(a, t, All);
        Assert.NotNull(b.Blocker);
        BatchSettings.ConfirmCopied(new[] { b, c });

        var results = new[] { a, b, c }.Select(r => PackImporter.Apply(r, cat, _paths, DateTime.Now)).ToList();

        Assert.All(results, r => Assert.StartsWith("_Licenses/", r.Record.LicenceFile));
        Assert.Single(results.Select(r => r.Record.LicenceFile).Distinct()); // same text stored once
        Assert.Single(Directory.GetFiles(Path.Combine(_root, "_Licenses")));
        Assert.True(File.Exists(_paths.Full($"{b.Destination}/Tree.fbx")));
        Assert.StartsWith(OrganisePlanner.Safe(b.Domain) + "/Seller/", b.Destination);
        // "Keep original archive" was copied: all three originals are kept in _Archives, none go to _ToDelete.
        foreach (var n in new[] { "Pack A.zip", "Pack B.zip", "Pack C.zip" })
            Assert.True(File.Exists(_paths.Full($"_Archives/{n}")), n);
        Assert.False(Directory.Exists(_paths.Full("_ToDelete/Imported archives")));
    }

    [Fact]
    public void Failed_or_blocked_pack_does_not_stop_the_others()
    {
        var cat = new Catalogue();
        var a = PackImporter.Analyse(Zip("~ TO SORT ~/A.zip", ("A/Rock.fbx", "fbx"), ("A/License.txt", "CC0")));
        var b = PackImporter.Analyse(Zip("~ TO SORT ~/B.zip", ("B/Tree.fbx", "fbx"))); // no licence: blocked
        int imported = 0;
        foreach (var r in new[] { b, a })
        {
            if (r.Blocker != null) continue;
            PackImporter.Apply(r, cat, _paths, DateTime.Now);
            imported++;
        }
        Assert.Equal(1, imported);
        Assert.True(File.Exists(_paths.Full("~ TO SORT ~/B.zip"))); // the blocked pack's archive is untouched
        Assert.True(File.Exists(_paths.Full("_ToDelete/Imported archives/A.zip"))); // moved, not deleted
    }
}
