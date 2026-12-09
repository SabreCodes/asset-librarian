using AssetLibrarian.Core.Import;
using AssetLibrarian.Core.Model;
using Xunit;

namespace AssetLibrarian.Tests;

public class LooseImportTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "al-loose-" + Guid.NewGuid().ToString("N"));
    private readonly string _pc;
    private readonly string _scratch;
    private readonly LibraryPaths _paths;

    public LooseImportTests()
    {
        _pc = _root + "-pc"; _scratch = _root + "-scratch";
        Directory.CreateDirectory(_root); Directory.CreateDirectory(_pc);
        _paths = new LibraryPaths(_root);
    }

    public void Dispose()
    {
        foreach (var d in new[] { _root, _pc, _scratch }) try { Directory.Delete(d, true); } catch (IOException) { }
    }

    private string PcFile(string name, string text)
    {
        var f = Path.Combine(_pc, "Door sounds", name);
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        File.WriteAllText(f, text);
        return f;
    }

    [Fact]
    public void Loose_files_import_as_one_pack_and_originals_stay_put()
    {
        var a = PcFile("Door_Open.wav", "RIFF a");
        var b = PcFile("Door_Close.wav", "RIFF b");
        Assert.Equal("Door Sounds", LooseFiles.SuggestName(new[] { a, b }), ignoreCase: true);
        Assert.Single(LooseFiles.Split(new[] { a, b }, onePack: true));
        Assert.Equal(2, LooseFiles.Split(new[] { a, b }, onePack: false).Count);

        var list = LooseFiles.Create("Door sounds", new[] { a, b }, _scratch);
        var r = PackImporter.Analyse(list);
        Assert.True(r.IsLoose);
        Assert.Equal(2, r.Entries.Count(e => e.Include));
        r.Vendor = "Sonniss"; r.Licence = "Sonniss GDC licence"; r.LicenceConfirmed = true;

        var cat = new Catalogue();
        var res = PackImporter.Apply(r, cat, _paths, DateTime.Now);
        Assert.Equal(2, res.Written);
        Assert.All(res.Record.Files, f => Assert.True(File.Exists(_paths.Full(f))));
        Assert.True(File.Exists(a)); Assert.True(File.Exists(b)); // copied, never moved or deleted
        Assert.Single(cat.Imported);
    }

    [Fact]
    public void Loose_files_can_be_added_to_a_pack_imported_before()
    {
        var cat = new Catalogue();
        var first = PackImporter.Analyse(LooseFiles.Create("Door sounds", new[] { PcFile("Door_Open.wav", "RIFF a") }, _scratch));
        first.Vendor = "Sonniss"; first.Licence = "Sonniss GDC licence"; first.LicenceConfirmed = true;
        var res1 = PackImporter.Apply(first, cat, _paths, DateTime.Now);
        var pack = Assert.Single(cat.Imported);
        var folder = Path.GetDirectoryName(res1.Record.Files[0])!.Replace('\\', '/');

        var more = PackImporter.Analyse(LooseFiles.Create("x", new[] { PcFile("Door_Slam.wav", "RIFF c") }, _scratch));
        Assert.True(LooseFiles.UseExistingPack(more, pack, _paths));
        Assert.Equal(pack.Name, more.Name);
        Assert.NotNull(more.LicenceFromFile); // the pack's stored licence is reused
        more.LicenceConfirmed = true;
        var res2 = PackImporter.Apply(more, cat, _paths, DateTime.Now);

        Assert.Single(cat.Imported); // merged, not a second pack
        Assert.Equal(2, pack.Files.Count);
        Assert.Contains(pack.Files, f => f.EndsWith("Door_Slam.wav") && f.StartsWith(folder));
        Assert.Same(pack, res2.Record);
    }

    [Fact]
    public void Picked_files_inside_the_library_move_to_ToDelete_not_deleted()
    {
        var inside = _paths.Full("~ TO SORT ~/Beep.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(inside)!);
        File.WriteAllText(inside, "RIFF");
        var r = PackImporter.Analyse(LooseFiles.Create("Beeps", new[] { inside }, _scratch));
        r.Vendor = "Me"; r.Licence = "CC0"; r.LicenceConfirmed = true;
        PackImporter.Apply(r, new Catalogue(), _paths, DateTime.Now);
        Assert.False(File.Exists(inside));
        Assert.True(File.Exists(_paths.Full("_ToDelete/Imported files/Beep.wav")));
    }

    [Fact]
    public void Existing_pack_folder_skips_unity_packages_and_source_folder()
    {
        var onlyUnity = new ImportedPack { Name = "Synty Town", Files = { "Unity Packages/Synty/Town.unitypackage" } };
        Assert.False(LooseFiles.CanAddTo(onlyUnity));

        var withSource = new ImportedPack { Name = "Synty Town", Vendor = "Synty", Licence = "Synty",
            Files = { "Unity Packages/Synty/Town.unitypackage", "Models/Synty/Town/_Source/FBX/House.fbx", "Models/Synty/Town/_Source/Textures/A.png" } };
        Assert.True(LooseFiles.CanAddTo(withSource));
        var r = PackImporter.Analyse(LooseFiles.Create("x", new[] { PcFile("Extra.wav", "RIFF") }, _scratch));
        Assert.True(LooseFiles.UseExistingPack(r, withSource, _paths));
        Assert.Equal("Models/Synty/Town", r.ExistingFolder);
    }
}
