using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Projects;

namespace AssetLibrarian.Tests;

/// <summary>Tools > Send files from a list: a JSON list sends files from original archives into a Unity project.</summary>
public class ProjectImportTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "al-plist-" + Guid.NewGuid().ToString("N"));
    private string Root => Path.Combine(_tmp, "archives");
    private string Proj => Path.Combine(_tmp, "My Game");
    private string Temp => Path.Combine(_tmp, "temp");
    private static readonly string A = new('a', 32), B = new('b', 32), C = new('c', 32);

    public ProjectImportTests()
    {
        foreach (var d in new[] { Root, Temp, Path.Combine(Proj, "Assets"), Path.Combine(Proj, "ProjectSettings") }) Directory.CreateDirectory(d);
    }
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch (IOException) { } }

    private static byte[] Package(params (string Guid, string Path, string Data, bool MetaFirst)[] items)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionMode.Compress, true))
        using (var tar = new TarWriter(gz))
            foreach (var (guid, path, data, metaFirst) in items)
            {
                void Add(string part, string text) => tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, $"{guid}/{part}") { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(text)) });
                if (metaFirst) Add("asset.meta", $"fileFormatVersion: 2\nguid: {guid}\n");
                Add("asset", data);
                if (!metaFirst) Add("asset.meta", $"fileFormatVersion: 2\nguid: {guid}\n");
                Add("pathname", path);
            }
        return ms.ToArray();
    }

    private static byte[] Zip(params (string Path, byte[] Data)[] items)
    {
        using var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var (p, d) in items) { using var s = z.CreateEntry(p).Open(); s.Write(d); }
        return ms.ToArray();
    }
    private static byte[] T(string s) => Encoding.UTF8.GetBytes(s);

    private static ProjectImportList List(object sources, object? groups = null) => ProjectImportList.Parse(JsonSerializer.Serialize(new
    {
        format = "asset-librarian-project-import", formatVersion = 1, project = new { name = "My Game", engine = "Unity" },
        archiveRoot = "X:\\Archives", groups = groups ?? Array.Empty<object>(), sources,
    }));

    private ProjectImportReport Send(ProjectImportList l, IReadOnlySet<string>? groups = null) =>
        ProjectImporter.Send(l, Root, Proj, groups ?? l.DefaultGroups(), l.Sources, _ => "CC0", tempBase: Temp);
    private string Read(string rel) => File.ReadAllText(Path.Combine(Proj, rel));
    private bool Has(string rel) => File.Exists(Path.Combine(Proj, rel));

    /// <summary>The same three kinds of source, from the archives given.</summary>
    private static object[] Sources(string outer) => new object[]
    {
        new { name = "Pack", kind = "unitypackage", container = new[] { outer, "Pack/Pack_Unity.unitypackage" }, files = new object[]
        {
            new { path = "Assets/Maker/Crate.prefab", guid = A, size = 12, role = "asset", groups = new[] { "props" } },
            new { path = "Assets/Maker/Crate.fbx", guid = B, size = 450, role = "support", groups = new[] { "props", "extra" } },
        } },
        new { name = "Pack source", kind = "archive", container = new[] { outer, "Pack/Source.zip" }, files = new object[]
        {
            new { path = "FBX/Head.fbx", to = "ArtSource/Bodies/Head.fbx", size = (int?)null, groups = new[] { "props" } },
            new { path = "FBX/Torso.fbx", to = "ArtSource/Bodies/Torso.fbx", size = (int?)5, groups = new[] { "extra" } },
        } },
    };
    private static readonly object[] Groups = { new { id = "props", name = "Props", enabled = true }, new { id = "extra", name = "Extra", enabled = false } };

    private void WriteZipPack() => File.WriteAllBytes(Path.Combine(Root, "Pack.zip"), Zip(
        ("Pack/Pack_Unity.unitypackage", Package((A, "Assets/Maker/Crate.prefab", "prefab-crate", false), (B, "Assets/Maker/Crate.fbx", string.Concat(Enumerable.Repeat("fbx-crate", 50)), true), (C, "Assets/Maker/Other.fbx", "other", true))),
        ("Pack/Source.zip", Zip(("FBX/Head.fbx", T("head")), ("FBX/Torso.fbx", T("torso")))),
        ("Pack/License.txt", T("Example licence. All terms on the site."))));

    [Theory]
    [InlineData("Pack.zip")]
    [InlineData("Pack.rar")] // solid: only unpacks front to back
    public void Sends_ticked_groups_from_nested_archives_with_meta_files(string outer)
    {
        WriteZipPack();
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Data", "import-list-solid.rar"), Path.Combine(Root, "Pack.rar"));
        var before = File.ReadAllBytes(Path.Combine(Root, outer));
        var r = Send(List(Sources(outer), Groups));
        Assert.Empty(r.Problems); Assert.Empty(r.Notes);
        Assert.Equal(3, r.Written);
        Assert.Equal("prefab-crate", Read("Assets/Maker/Crate.prefab"));
        Assert.Contains("guid: " + A, Read("Assets/Maker/Crate.prefab.meta"));
        Assert.Contains("guid: " + B, Read("Assets/Maker/Crate.fbx.meta")); // one of its groups is on
        Assert.Equal("head", Read("ArtSource/Bodies/Head.fbx"));
        Assert.False(Has("ArtSource/Bodies/Torso.fbx"));
        Assert.False(Has("Assets/Maker/Other.fbx"));
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(Root, outer)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Temp));
        Assert.Empty(Directory.EnumerateFiles(Proj, "*.tmp", SearchOption.AllDirectories));
        var links = ProjectSync.Load(Proj).Links;
        Assert.Equal(new[] { "Pack", "Pack source" }, links.Select(l => l.Name));
        Assert.All(links, l => { Assert.True(l.IsImport); Assert.Equal("CC0", l.Licence); Assert.Equal(LinkState.InUnity, ProjectSync.Status(Proj, l, true).State); });
    }

    [Fact]
    public void Every_source_is_tracked_when_they_come_from_different_archives()
    {
        object One(string n) => new { name = n, kind = "archive", container = new[] { n + ".zip" }, files = new[] { new { path = "a.fbx", to = $"Assets/{n}/a.fbx" } } };
        foreach (var n in new[] { "One", "Two", "Three" }) File.WriteAllBytes(Path.Combine(Root, n + ".zip"), Zip(("a.fbx", T(n))));
        Assert.Equal(3, Send(List(new[] { One("One"), One("Two"), One("Three") })).Written);
        var links = ProjectSync.Load(Proj).Links;
        Assert.Equal(new[] { "One", "Two", "Three" }, links.Select(l => l.Name));
        Assert.All(links, l => Assert.Single(l.Copies));
    }

    [Fact]
    public void Sending_again_adds_only_what_is_missing_and_keeps_edits()
    {
        WriteZipPack();
        var l = List(Sources("Pack.zip"), Groups);
        Send(l);
        File.WriteAllText(Path.Combine(Proj, "Assets/Maker/Crate.prefab"), "edited in Unity");
        File.Delete(Path.Combine(Proj, "ArtSource/Bodies/Head.fbx"));
        var m = ProjectSync.Load(Proj);
        Assert.Contains("JSON list", ProjectSync.Status(Proj, m.Links[1], true).Text);
        Assert.Single(ProjectSync.Sync(Proj, m, _ => null, (_, _, _) => Array.Empty<AssetRecord>()).Problems);

        var r = Send(l, new HashSet<string> { "props", "extra" });
        Assert.Equal(2, r.Written); // Head again, Torso new
        Assert.Equal(2, r.AlreadyThere);
        Assert.Equal("edited in Unity", Read("Assets/Maker/Crate.prefab"));
        Assert.Equal(2, ProjectSync.Load(Proj).Links.Count);
        Assert.Equal(4, ProjectSync.Load(Proj).Links.Sum(x => x.Copies.Count));
    }

    [Fact]
    public void Keeps_the_projects_copy_of_a_file_with_the_same_id_or_path()
    {
        WriteZipPack();
        Directory.CreateDirectory(Path.Combine(Proj, "Assets", "Moved")); Directory.CreateDirectory(Path.Combine(Proj, "Assets", "Maker"));
        File.WriteAllText(Path.Combine(Proj, "Assets/Moved/Crate.prefab"), "mine");
        File.WriteAllText(Path.Combine(Proj, "Assets/Moved/Crate.prefab.meta"), $"fileFormatVersion: 2\nguid: {A}\n");
        File.WriteAllText(Path.Combine(Proj, "Assets/Maker/Crate.fbx"), "another file");
        var r = Send(List(Sources("Pack.zip"), Groups));
        Assert.Equal(1, r.Written);
        Assert.Equal(2, r.AlreadyThere);
        Assert.False(Has("Assets/Maker/Crate.prefab"));
        Assert.Equal("another file", Read("Assets/Maker/Crate.fbx"));
        Assert.False(Has("Assets/Maker/Crate.fbx.meta"));
        Assert.Contains("another Unity id", Assert.Single(r.Notes));
        // The user's own files are never tracked, so never removed.
        Assert.Equal("Pack source", Assert.Single(ProjectSync.Load(Proj).Links).Name);
    }

    [Fact]
    public void Removing_moves_every_file_to_the_library_and_put_back_restores_both_sources()
    {
        WriteZipPack();
        Send(List(Sources("Pack.zip"), Groups));
        File.WriteAllText(Path.Combine(Proj, "ArtSource", "mine.txt"), "mine");
        var m = ProjectSync.Load(Proj);
        var lib = new LibraryPaths(Path.Combine(_tmp, "lib"));
        var (moved, batch, problems) = ProjectSync.Remove(Proj, m, ProjectSync.PlanRemoval(Proj, m, m.Links.ToList()), lib);
        Assert.Empty(problems);
        Assert.Equal(3, moved);
        Assert.False(Has("ArtSource/Bodies/Head.fbx")); Assert.False(Has("Assets/Maker/Crate.prefab.meta"));
        Assert.True(Has("ArtSource/mine.txt")); Assert.True(Directory.Exists(Path.Combine(Proj, "Assets")));
        Assert.Empty(ProjectSync.Load(Proj).Links);
        var (restored, left) = ProjectSync.PutBack(batch);
        Assert.Equal(3, restored); Assert.Empty(left);
        Assert.Equal(2, ProjectSync.Load(Proj).Links.Count);
        Assert.Equal("head", Read("ArtSource/Bodies/Head.fbx"));
    }

    [Fact]
    public void A_missing_or_damaged_archive_is_reported_and_the_rest_still_sends()
    {
        WriteZipPack();
        File.WriteAllText(Path.Combine(Root, "Broken.zip"), "this is not a zip");
        File.WriteAllText(Path.Combine(Root, "loose.wav"), "sound");
        object One(string container, string path, string to) => new { name = to, kind = "archive", container = new[] { container }, files = new[] { new { path, to } } };
        var l = List(new object[]
        {
            One("Broken.zip", "a.fbx", "Assets/a.fbx"), One("Gone.zip", "b.fbx", "Assets/b.fbx"), One("Pack.zip", "nope.fbx", "Assets/c.fbx"), One("../outside.zip", "d.fbx", "Assets/d.fbx"),
            new { name = "Loose", kind = "loose", container = Array.Empty<string>(), files = new[] { new { path = "loose.wav", to = "Assets/Audio/loose.wav", size = 99 }, new { path = "none.wav", to = "Assets/Audio/none.wav", size = 1 } } },
        });
        var r = Send(l);
        Assert.Equal(1, r.Written);
        Assert.Equal(5, r.Problems.Count);
        Assert.Contains("the list says 99", Assert.Single(r.Notes));
        Assert.Equal("Loose", Assert.Single(ProjectSync.Load(Proj).Links).Name);
    }

    [Fact]
    public void Cancelling_leaves_no_half_files_and_sending_again_carries_on()
    {
        WriteZipPack();
        var l = List(Sources("Pack.zip"), Groups);
        using var cts = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() => ProjectImporter.Send(l, Root, Proj, l.DefaultGroups(), l.Sources, null, new Now(p => { if (p.Done == 1) cts.Cancel(); }), cts.Token, Temp));
        Assert.Empty(Directory.EnumerateFiles(Proj, "*.tmp", SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Temp));
        Assert.Single(ProjectSync.Load(Proj).Links.SelectMany(x => x.Copies)); // what was sent is tracked
        Assert.Equal(2, Send(l).Written);
    }
    private sealed class Now(Action<Core.Scanning.ScanProgress> a) : IProgress<Core.Scanning.ScanProgress> { public void Report(Core.Scanning.ScanProgress p) => a(p); }

    [Theory]
    [InlineData("Assets/Art/Rock 1.fbx", true)]
    [InlineData("ArtSource/Rock.fbx", true)]
    [InlineData("Assets/../ProjectSettings/x.asset", false)]
    [InlineData("ProjectSettings/x.asset", false)]
    [InlineData("Packages/manifest.json", false)]
    [InlineData(".git/hooks/pre-commit", false)]
    [InlineData("C:/Windows/x.dll", false)]
    [InlineData("/etc/x", false)]
    [InlineData("Assets/x.meta", false)]
    [InlineData("Assets/con.txt", false)]
    [InlineData("rock.fbx", false)]
    public void Only_writes_inside_the_projects_own_folders(string to, bool ok)
    {
        Assert.Equal(ok, ProjectImportList.SafeTarget(to));
        var l = List(new[] { new { name = "S", kind = "loose", files = new[] { new { path = "a", to } } } });
        Assert.Equal(ok ? 0 : 1, l.Problems.Count);
        Assert.Equal(ok ? 1 : 0, l.Sources.Count);
    }

    [Fact]
    public void Says_plainly_when_a_file_is_not_a_list()
    {
        Assert.Contains("isn't valid JSON", Assert.Throws<InvalidDataException>(() => ProjectImportList.Parse("{oops")).Message);
        Assert.Contains("isn't a project import list", Assert.Throws<InvalidDataException>(() => ProjectImportList.Parse("{}")).Message);
        Assert.Contains("version 2", Assert.Throws<InvalidDataException>(() => ProjectImportList.Parse("{\"format\":\"asset-librarian-project-import\",\"formatVersion\":2}")).Message);
    }

    [Fact]
    public void Matches_the_project_by_any_of_its_names_but_never_guesses()
    {
        var game = new ProjectEntry { Name = "space-game", UnityPath = Proj };
        var other = new ProjectEntry { Name = "Other", UnityPath = Path.Combine(_tmp, "Other") };
        var wanted = new ImportListProject { Name = "Star Quest", AlsoKnownAs = new() { "Space Game" } };
        Assert.Same(game, ProjectImportList.Match(wanted, new[] { other, game }));
        Assert.Same(game, ProjectImportList.Match(new() { Name = "My Game" }, new[] { other, game })); // the folder's name
        Assert.Null(ProjectImportList.Match(new() { Name = "Space" }, new[] { other, game }));
        Assert.Null(ProjectImportList.Match(wanted, new[] { game, new ProjectEntry { Name = "Star Quest", UnityPath = other.UnityPath } }));
        Assert.Null(ProjectImportList.Match(wanted, new[] { new ProjectEntry { Name = "Star Quest", UnityPath = Proj, App = ProjectApp.Godot } }));
    }

    [Fact]
    public void Licence_comes_from_the_library_first_and_a_file_in_the_archive_is_never_confirmed()
    {
        WriteZipPack();
        File.WriteAllBytes(Path.Combine(Root, "Nc.zip"), Zip(("a.fbx", T("a")), ("License.txt", T("Licensed CC BY-NC 4.0, non-commercial use only."))));
        File.WriteAllBytes(Path.Combine(Root, "Many.zip"), Zip(("One/a.fbx", T("a")), ("Two/License.txt", T("CC0"))));
        object One(string container, string path) => new { name = container, kind = "archive", container = new[] { container }, files = new[] { new { path, to = "Assets/a.fbx" } } };
        var l = List(Sources("Pack.zip").Take(1).Concat(new[] { One("Nc.zip", "a.fbx"), One("Many.zip", "One/a.fbx"), One("Gone.zip", "a.fbx") }));
        ImportSourceCheck Check(int i, params (LibraryPaths, Catalogue)[] libs) => ImportLicences.Check(l.Sources[i], Root, libs);
        Assert.Equal(ImportLicenceState.NotConfirmed, Check(0).Licence.State);
        Assert.Contains("Pack/License.txt", Check(0).Licence.Text);
        Assert.Equal(ImportLicenceState.Restricted, Check(1).Licence.State);
        Assert.Contains("No licence found", Check(2).Licence.Text); // the licence of another pack in the same archive says nothing about this one
        Assert.NotNull(Check(3).Missing);

        var cat = new Catalogue { Imported = { new ImportedPack { Name = "Crates", SourceName = "Pack.zip", Licence = "CC0" } } };
        var known = Check(0, (new LibraryPaths(Path.Combine(_tmp, "lib")), cat)).Licence;
        Assert.Equal(ImportLicenceState.Known, known.State);
        Assert.StartsWith("CC0", known.Text);
    }
}
