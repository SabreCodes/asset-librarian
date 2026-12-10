using AssetLibrarian.Core.Model;

namespace AssetLibrarian.Tests;

public class ImportTargetTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("al-target-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private string Library(string name, bool scanned)
    {
        var root = Path.Combine(_dir, name);
        Directory.CreateDirectory(root);
        if (scanned) CatalogueStore.Save(new LibraryPaths(root), new Catalogue());
        return root;
    }

    [Fact]
    public void A_saved_catalogue_means_scanned()
    {
        Assert.True(ImportTarget.IsScanned(Library("Old", scanned: true)));
        Assert.False(ImportTarget.IsScanned(Library("New", scanned: false)));
    }

    [Fact]
    public void New_unscanned_library_from_this_setup_is_suggested_even_when_not_main()
    {
        var old = Library("Old", true);
        var fresh = Library("New", false);
        Assert.Equal(fresh, ImportTarget.Suggest(new[] { old, fresh }, main: old, addedNow: new[] { fresh }));
    }

    [Fact]
    public void Main_library_is_suggested_when_nothing_new_was_added()
    {
        var old = Library("Old", true);
        var other = Library("Other", false); // never scanned, but not added in this setup
        Assert.Equal(old, ImportTarget.Suggest(new[] { old, other }, main: old, addedNow: Array.Empty<string>()));
    }

    [Fact]
    public void A_new_library_that_is_already_scanned_is_not_preferred_over_main()
    {
        var main = Library("Main", true);
        var added = Library("Existing", true); // an existing Asset Librarian library added back to the list
        Assert.Equal(main, ImportTarget.Suggest(new[] { main, added }, main, new[] { added }));
    }

    [Fact]
    public void Not_scanned_lists_only_existing_unscanned_libraries()
    {
        var a = Library("A", true);
        var b = Library("B", false);
        var missing = Path.Combine(_dir, "Unplugged");
        Assert.Equal(new[] { b }, ImportTarget.NotScanned(new[] { a, b, missing }));
    }
}
