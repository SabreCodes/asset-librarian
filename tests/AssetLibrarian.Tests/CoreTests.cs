using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using AssetLibrarian.Core.Scanning;

namespace AssetLibrarian.Tests;

public class NamingTests
{
    [Theory]
    [InlineData("~ TO SORT ~/POLYGON_Holiday_2025_Unity_2022_3_v1_1_1_URP.unitypackage", "POLYGON Holiday 2025")]
    [InlineData("~ TO SORT ~/POLYGON_Pumpkins_SourceFiles_v2.zip", "POLYGON Pumpkins")]
    [InlineData("~ TO SORT ~/POLYGON_Bow_Crossbow_Unity_2022_3_v1.2.1.unitypackage", "POLYGON Bow Crossbow")]
    [InlineData("~ TO SORT ~/POLYGON_WaterGuns_Unity_SourceFiles_v2.zip", "POLYGON WaterGuns")]
    [InlineData("~ TO SORT ~/SIMPLE_FX_Unity_2020_3_v1_2.unitypackage", "SIMPLE FX")]
    [InlineData("FX/Sonniss.com - GDC 2024 - Game Audio Bundle", "Sonniss.com - GDC 2024 - Game Audio Bundle")]
    [InlineData("_Archives/Zombie Apocalypse Kit - March 2024-20261204T062402Z-1-001.zip", "Zombie Apocalypse Kit - March 2024")]
    [InlineData("3D/Quaternius/Alien Animated - April 2019-20261204T063622Z-1-001 (2)", "Alien Animated - April 2019 (2)")]
    public void NiceName_strips_versions(string key, string expected) => Assert.Equal(expected, PackDetector.NiceName(key));

    [Theory]
    [InlineData("FX/400 Sounds Pack/Footsteps/a.wav", "FX/400 Sounds Pack")]
    [InlineData("~ TO SORT ~/thing.unitypackage", "~ TO SORT ~/thing.unitypackage")]
    [InlineData("3D/Synty/POLYGON Pumpkins/Models/a.fbx", "3D/Synty/POLYGON Pumpkins")]
    [InlineData("SomePack/Models/a.fbx", "SomePack")]
    [InlineData("_Inbox/POLYGON Pumpkins/FBX/a.fbx", "_Inbox/POLYGON Pumpkins")]
    public void PackKey(string path, string expected) => Assert.Equal(expected, PackDetector.PackKeyFor(path));

    [Fact]
    public void Vendors() => Assert.Equal("Synty", PackDetector.GuessVendor("~ TO SORT ~/SIDEKICK_Starter_Unity_2021_3_v1_0_4.unitypackage", [], null).Vendor);
}

public class SafetyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "al-test-" + Guid.NewGuid().ToString("N"));
    public SafetyTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, true);

    private string Write(string rel, string content = "x")
    {
        var p = Path.Combine(_root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, content);
        return p;
    }

    [Fact]
    public void Move_never_overwrites_and_undo_restores()
    {
        Write("A/a.txt", "one");
        Write("B/a.txt", "two");
        var paths = new LibraryPaths(_root);
        var ops = new FileOps(paths);
        var batch = ops.NewBatch();
        Assert.NotNull(ops.Move("A/a.txt", "B/a.txt", batch, "t"));
        Assert.Equal("one", File.ReadAllText(Path.Combine(_root, "A/a.txt")));
        Assert.Equal("two", File.ReadAllText(Path.Combine(_root, "B/a.txt")));

        Assert.Null(ops.Move("A/a.txt", "C/a.txt", batch, "t"));
        ops.Undo(batch);
        Assert.True(File.Exists(Path.Combine(_root, "A/a.txt")));
        Assert.False(File.Exists(Path.Combine(_root, "C/a.txt")));
    }

    [Fact]
    public void Delete_list_only_quarantines_ticked_and_emptying_needs_word()
    {
        Write("P/keep.wav"); Write("P/drop.wav");
        var paths = new LibraryPaths(_root);
        var cat = new Scanner(_root).Scan(null);
        var list = Write("list.csv", "path,reason\nP/keep.wav,dup\nP/drop.wav,dup\nP/missing.wav,gone\n");
        var cands = Quarantine.ReadList(list, cat, paths);
        Assert.Equal(DeleteCandidateStatus.Missing, cands[2].Status);
        Assert.All(cands, c => Assert.False(c.Approved));

        cands[1].Approved = true;
        Quarantine.MoveToQuarantine(cands, cat, paths);
        Assert.True(File.Exists(Path.Combine(_root, "P/keep.wav")));
        Assert.True(File.Exists(Path.Combine(_root, "_ToDelete/P/drop.wav")));

        Assert.Throws<InvalidOperationException>(() => Quarantine.EmptyPermanently(paths, "delete"));
        Assert.True(File.Exists(Path.Combine(_root, "_ToDelete/P/drop.wav")));
        Assert.Equal(1, Quarantine.EmptyPermanently(paths, "DELETE"));
        Assert.True(File.Exists(Path.Combine(_root, "P/keep.wav")));
    }

    [Fact]
    public void UnityPackage_listing_and_guid_closure()
    {
        var pkg = Path.Combine(_root, "Test_Unity_2022_3_v1_0.unitypackage");
        using (var fs = File.Create(pkg))
        using (var gz = new GZipStream(fs, CompressionLevel.Fastest))
        using (var tar = new TarWriter(gz))
        {
            void Add(string name, string content)
            {
                var e = new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(content)) };
                tar.WriteEntry(e);
            }
            var prefab = new string('a', 32); var mat = new string('b', 32); var tex = new string('c', 32);
            Add($"{prefab}/asset", $"%YAML 1.1\n m_Materials:\n  - {{fileID: 2100000, guid: {mat}, type: 2}}\n");
            Add($"{prefab}/pathname", "Assets/Test/Prefabs/Thing.prefab");
            Add($"{mat}/pathname", "Assets/Test/Materials/Thing.mat");
            Add($"{mat}/asset", $"%YAML 1.1\n m_Texture: {{fileID: 2800000, guid: {tex}, type: 3}}\n");
            Add($"{tex}/asset", "\x89PNG fake");
            Add($"{tex}/asset.meta", "guid: " + tex);
            Add($"{tex}/pathname", "Assets/Test/Textures/Thing.png");
        }
        var cat = new Scanner(_root).Scan(null);
        var prefabRec = cat.Assets.Single(a => a.Name == "Thing.prefab");
        var related = new RelationFinder(cat).Find(prefabRec);
        Assert.Contains(related.Required, r => r.Name == "Thing.mat");
        Assert.Contains(related.Required, r => r.Name == "Thing.png");
    }
}

public class SyncTests
{
    [Fact]
    public void Blob_sha_matches_git()
    {
        // `printf 'hello\n' | git hash-object --stdin`
        Assert.Equal("ce013625030ba8dba906f756967f9e9ca394464a",
            AssetLibrarian.Core.Sync.GitHubSync.GitBlobSha(Encoding.UTF8.GetBytes("hello\n")));
    }

    [Fact]
    public void Catalogue_export_has_summary_and_pack_files()
    {
        var cat = new Catalogue { LibraryRoot = "D:/Lib" };
        cat.Assets.Add(new AssetRecord { Id = "FX/P/a.wav", Path = "FX/P/a.wav", Name = "a.wav", Kind = AssetKind.Audio, Size = 10, PackKey = "FX/P" });
        cat.Packs.Add(new PackInfo { Key = "FX/P", Name = "P", Vendor = "V" });
        var files = AssetLibrarian.Core.Export.CatalogueExporter.Build(cat);
        Assert.Contains("summary.md", files.Keys);
        Assert.Contains("files/FX_P.csv", files.Keys);
        Assert.Contains("FX/P/a.wav", files["files/FX_P.csv"]);
    }
}

public class FakeGitHub : HttpMessageHandler
{
    public readonly List<string> Calls = new();
    public string? Branch;               // commit sha the branch points at
    public Dictionary<string, string> Tree = new();
    private readonly Dictionary<string, Dictionary<string, string>> _trees = new();
    private readonly Dictionary<string, string> _commitTree = new();
    private int _n;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        var path = req.RequestUri!.AbsolutePath;
        Calls.Add($"{req.Method} {path}");
        var body = req.Content == null ? null : System.Text.Json.Nodes.JsonNode.Parse(await req.Content.ReadAsStringAsync(ct));
        System.Text.Json.Nodes.JsonObject J(object o) => (System.Text.Json.Nodes.JsonObject)System.Text.Json.JsonSerializer.SerializeToNode(o)!;
        HttpResponseMessage Ok(object o) => new(System.Net.HttpStatusCode.OK) { Content = new StringContent(J(o).ToJsonString()) };
        if (path == "/user") return Ok(new { login = "me" });
        if (path.EndsWith("/git/ref/heads/catalogue"))
            return Branch == null ? new(System.Net.HttpStatusCode.NotFound) : Ok(new { @object = new { sha = Branch } });
        if (path.Contains("/git/commits/")) return Ok(new { tree = new { sha = _commitTree[path.Split('/').Last()] } });
        if (path.Contains("/git/trees/"))
        {
            var t = _trees[path.Split('/').Last()];
            return Ok(new { tree = t.Select(kv => new { path = kv.Key, type = "blob", sha = kv.Value }).ToArray() });
        }
        if (path.EndsWith("/git/blobs"))
        {
            var bytes = Convert.FromBase64String(body!["content"]!.GetValue<string>());
            return Ok(new { sha = AssetLibrarian.Core.Sync.GitHubSync.GitBlobSha(bytes) });
        }
        if (path.EndsWith("/git/trees"))
        {
            var id = "tree" + ++_n;
            _trees[id] = body!["tree"]!.AsArray().ToDictionary(e => e!["path"]!.GetValue<string>(), e => e!["sha"]!.GetValue<string>());
            return Ok(new { sha = id });
        }
        if (path.EndsWith("/git/commits"))
        {
            var id = "commit" + ++_n;
            _commitTree[id] = body!["tree"]!.GetValue<string>();
            return Ok(new { sha = id });
        }
        if (path.EndsWith("/git/refs") || path.EndsWith("/git/refs/heads/catalogue"))
        {
            Branch = body!["sha"]!.GetValue<string>();
            return Ok(new { });
        }
        return new(System.Net.HttpStatusCode.NotFound);
    }
}

public class GitHubSyncFlowTests
{
    [Fact]
    public async Task Creates_branch_then_only_uploads_changes()
    {
        var gh = new FakeGitHub();
        var sync = new AssetLibrarian.Core.Sync.GitHubSync("o", "r", "catalogue", "t", gh);
        var r1 = await sync.PushAsync(new() { ["a.md"] = "one", ["b.csv"] = "two" }, "m");
        Assert.True(r1.Changed); Assert.Equal(2, r1.Uploaded);
        Assert.Contains(gh.Calls, c => c == "POST /repos/o/r/git/refs");

        var r2 = await sync.PushAsync(new() { ["a.md"] = "one", ["b.csv"] = "two" }, "m");
        Assert.False(r2.Changed);

        var r3 = await sync.PushAsync(new() { ["a.md"] = "one", ["b.csv"] = "changed" }, "m");
        Assert.True(r3.Changed); Assert.Equal(1, r3.Uploaded);
        Assert.Contains(gh.Calls, c => c == "PATCH /repos/o/r/git/refs/heads/catalogue");
    }
}

public class ReviewFixTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "al-fix-" + Guid.NewGuid().ToString("N"));
    public ReviewFixTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void Containment_checks_folder_boundary()
    {
        Assert.False(PathSafety.IsInside(Path.Combine(_root + "Backup", "x"), _root));
        Assert.True(PathSafety.IsInside(Path.Combine(_root, "a", "x"), _root));
    }

    [Fact]
    public void Failed_undo_stays_undoable()
    {
        File.WriteAllText(Path.Combine(_root, "a.txt"), "1");
        var paths = new LibraryPaths(_root);
        var ops = new FileOps(paths);
        var batch = ops.NewBatch();
        Assert.Null(ops.Move("a.txt", "b/a.txt", batch, "t"));
        File.WriteAllText(Path.Combine(_root, "a.txt"), "blocker");
        Assert.Single(ops.Undo(batch));
        Assert.Contains(ops.UndoableBatches(), b => b.Batch == batch);
        File.Delete(Path.Combine(_root, "a.txt")); // test cleanup of our own blocker file
        Assert.Empty(ops.Undo(batch));
        Assert.DoesNotContain(ops.UndoableBatches(), b => b.Batch == batch);
    }

    [Fact]
    public void Corrupt_zip_gives_one_record()
    {
        File.WriteAllText(Path.Combine(_root, "broken.zip"), "not a zip");
        var cat = new Scanner(_root).Scan(null);
        Assert.Single(cat.Assets, a => a.Path == "broken.zip");
    }
}

public class V02Tests
{
    [Theory]
    [InlineData("_Archives/Simple Nature Pack - Dec 2016.zip", "Unknown")]
    [InlineData("_Inbox/SIMPLE_Sky_Unity_2022_3_v1_3_0.unitypackage", "Synty")]
    [InlineData("_Inbox/POLYGON_Xmas_SourceFiles.zip", "Synty")]
    public void Synty_rule_needs_their_capitals(string key, string vendor) =>
        Assert.Equal(vendor, PackDetector.GuessVendor(key, Array.Empty<string>(), null).Vendor);

    [Fact]
    public void Zip_takes_vendor_from_its_extracted_folder()
    {
        var folder = new PackInfo { Key = "3D/Quaternius/Knight", Name = "Knight", Vendor = "Quaternius", Licence = "CC0 - check pack" };
        var zip = new PackInfo { Key = "_Archives/Knight.zip", Name = "Knight", Vendor = "Unknown", Licence = "Unknown" };
        var edited = new PackInfo { Key = "_Archives/Knight (old).zip", Name = "Knight", Vendor = "Unknown", Licence = "Unknown", UserEdited = true };
        var other = new PackInfo { Key = "3D/Unknown/Pirate Kit", Name = "Pirate Kit", Vendor = "Unknown", Licence = "Unknown" };
        Scanner.ShareVendors(new() { folder, zip, edited, other });
        Assert.Equal(("Quaternius", "CC0 - check pack"), (zip.Vendor, zip.Licence));
        Assert.Equal("Unknown", edited.Vendor);
        Assert.Equal("Unknown", other.Vendor);
    }

    [Fact]
    public void Unity_packages_are_gathered_in_one_folder()
    {
        var a = new AssetRecord { Path = "3D/Synty/POLYGON Xmas/UnityPackage/POLYGON_Xmas.unitypackage", Name = "POLYGON_Xmas.unitypackage", Kind = AssetKind.UnityPackage };
        a.PackKey = a.Path;
        var pack = new PackInfo { Key = a.Path, Name = "POLYGON Xmas", Vendor = "Synty", Domain = "3D" };
        Assert.Equal("Unity Packages/Synty/POLYGON_Xmas.unitypackage", OrganisePlanner.Destination(a, pack));
    }

    [Fact]
    public void Project_picker_forgives_repo_and_Assets_folders()
    {
        var root = Path.Combine(Path.GetTempPath(), "al-proj-" + Guid.NewGuid().ToString("N"));
        var proj = Path.Combine(root, "MyRepo", "MyGame");
        Directory.CreateDirectory(Path.Combine(proj, "Assets"));
        Directory.CreateDirectory(Path.Combine(proj, "ProjectSettings"));
        try
        {
            Assert.Equal(proj, AssetLibrarian.Core.Export.UnityExporter.FindProjectNear(proj));
            Assert.Equal(proj, AssetLibrarian.Core.Export.UnityExporter.FindProjectNear(Path.Combine(proj, "Assets")));
            Assert.Equal(proj, AssetLibrarian.Core.Export.UnityExporter.FindProjectNear(Path.Combine(root, "MyRepo")));
            Assert.Equal(proj, AssetLibrarian.Core.Export.UnityExporter.FindProjectNear(root));
            Directory.CreateDirectory(Path.Combine(root, "Other", "Assets"));
            Directory.CreateDirectory(Path.Combine(root, "Other", "ProjectSettings"));
            Assert.Null(AssetLibrarian.Core.Export.UnityExporter.FindProjectNear(root)); // two projects: make the user choose
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Blender_helpers()
    {
        Assert.True(AssetLibrarian.Core.Blender.BlendSplitter.VersionOf("Blender 5.1") > AssetLibrarian.Core.Blender.BlendSplitter.VersionOf("Blender 4.2"));
        Assert.True(AssetLibrarian.Core.Blender.BlendSplitter.VersionOf("Blender 4.10") > AssetLibrarian.Core.Blender.BlendSplitter.VersionOf("Blender 4.9"));
        Assert.Equal(Path.Combine("a", "props (split)"), AssetLibrarian.Core.Blender.BlendSplitter.OutputDirFor(Path.Combine("a", "props.blend")));
        using var s = typeof(AssetLibrarian.Core.Blender.BlendSplitter).Assembly.GetManifestResourceStream("blend_split.py");
        Assert.NotNull(s); // the Blender script ships inside the app
    }

    [Fact]
    public void Split_all_targets_inbox_carries_vendor_and_hides_sources()
    {
        var inPack = new AssetRecord { Path = "3D/Quaternius/Props Pack/SourceArt/props.blend", Name = "props.blend", PackKey = "3D/Quaternius/Props Pack" };
        var alone = new AssetRecord { Path = "vehicles.blend", Name = "vehicles.blend", PackKey = "vehicles.blend" };
        Assert.Equal("_Inbox/Props Pack/props", AssetLibrarian.Core.Blender.BlendBatch.OutputRelFor(inPack));
        Assert.Equal("_Inbox/vehicles", AssetLibrarian.Core.Blender.BlendBatch.OutputRelFor(alone));

        var cat = new Catalogue { Packs = { new PackInfo { Key = "3D/Quaternius/Props Pack", Vendor = "Quaternius", Licence = "CC0", Domain = "3D" } } };
        AssetLibrarian.Core.Blender.BlendBatch.CarryPackDetails(cat, "3D/Quaternius/Props Pack", "_Inbox/Props Pack/props");
        Assert.Contains(cat.Packs, p => p.Key == "_Inbox/Props Pack" && p.Vendor == "Quaternius" && p.UserEdited);

        var root = Path.Combine(Path.GetTempPath(), "al-bs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "_Blend Sources"));
        File.WriteAllText(Path.Combine(root, "_Blend Sources", "a.blend"), "x");
        File.WriteAllText(Path.Combine(root, "b.blend"), "x");
        try
        {
            var scanned = new Scanner(root).Scan(null);
            Assert.Single(scanned.Assets);
            Assert.Equal("b.blend", scanned.Assets[0].Path);
            Assert.Single(AssetLibrarian.Core.Blender.BlendBatch.Candidates(scanned));
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("POLYGON_Xmas_Unity_2022_3_v1_2_1.unitypackage", "POLYGON Xmas")]
    [InlineData("POLYGON_Xmas_SourceFiles_v2.zip", "POLYGON Xmas")]
    [InlineData("POLYGON_Xmas_ICON.png", "POLYGON Xmas")]
    [InlineData("ICON_POLYGON_Xmas.png", "POLYGON Xmas")]
    [InlineData("POLYGON_Xmas_SourceFiles_v2 (1).zip", "POLYGON Xmas")]
    [InlineData("POLYGON_Generic_SourceFiles_v3.zip", "POLYGON Generic")]
    [InlineData("SIMPLE_Sky_Unity_2022_3_v1_3_0.unitypackage", "SIMPLE Sky")]
    [InlineData("holiday photos.zip", null)]
    [InlineData("POLYGON_Xmas_Unity.unitypackage.crdownload", null)]
    [InlineData("Simple Nature Pack.zip", null)]
    [InlineData("Synty - POLYGON_Xmas.zip", "POLYGON Xmas")]
    [InlineData("Synty - POLYGON Generic.zip", "POLYGON Generic")]
    public void Synty_download_names(string file, string? pack) =>
        Assert.Equal(pack, AssetLibrarian.Core.Import.SyntyImport.PackNameFor(file));

    [Fact]
    public void Import_downloads_groups_moves_notes_and_undoes()
    {
        var root = Path.Combine(Path.GetTempPath(), "al-imp-" + Guid.NewGuid().ToString("N"));
        var lib = Path.Combine(root, "lib"); var dl = Path.Combine(root, "Downloads");
        Directory.CreateDirectory(lib); Directory.CreateDirectory(dl);
        try
        {
            var pkg = Path.Combine(dl, "POLYGON_Xmas_Unity_2022_3_v1_2_1.unitypackage");
            using (var fs = File.Create(pkg))
            using (var gz = new GZipStream(fs, CompressionLevel.Fastest))
            using (var tar = new TarWriter(gz))
            {
                var g = new string('d', 32);
                tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, $"{g}/pathname") { DataStream = new MemoryStream(Encoding.UTF8.GetBytes("Assets/Synty/PolygonGeneric/Materials/A.mat")) });
                tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, $"{g}/asset") { DataStream = new MemoryStream(Encoding.UTF8.GetBytes("x")) });
            }
            File.WriteAllText(Path.Combine(dl, "POLYGON_Xmas_SourceFiles_v2.zip"), "z");
            File.WriteAllText(Path.Combine(dl, "POLYGON_Xmas_ICON.png"), "p");
            File.WriteAllText(Path.Combine(dl, "POLYGON_Generic_SourceFiles_v3.zip"), "z");
            File.WriteAllText(Path.Combine(dl, "tax return.pdf"), "keep me");

            var paths = new LibraryPaths(lib);
            var ip = AssetLibrarian.Core.Import.SyntyImport.Plan(dl, paths);
            Assert.Equal(4, ip.Plan.Moves.Count);
            Assert.Equal(new[] { "~ TO SORT ~/Synty - POLYGON Generic.zip", "~ TO SORT ~/Synty - POLYGON Xmas.zip" }, ip.PackZips.OrderBy(x => x));
            Assert.Contains("tax return.pdf", ip.Ignored);

            var (moved, failures) = AssetLibrarian.Core.Import.SyntyImport.Apply(ip, paths, new DateTime(2026, 12, 5));
            Assert.Equal(4, moved); Assert.Empty(failures);
            var xmasZip = Path.Combine(lib, "~ TO SORT ~", "Synty - POLYGON Xmas.zip");
            using (var z = ZipFile.OpenRead(xmasZip))
            {
                Assert.Equal(new[] { "POLYGON_Xmas_ICON.png", "POLYGON_Xmas_SourceFiles_v2.zip", "POLYGON_Xmas_Unity_2022_3_v1_2_1.unitypackage", "Requires POLYGON Generic.txt", "Synty licence.txt" },
                    z.Entries.Select(e => e.FullName).OrderBy(x => x, StringComparer.Ordinal));
                using var r = new StreamReader(z.GetEntry("Synty licence.txt")!.Open());
                Assert.Contains("One Time Purchase Licence", r.ReadToEnd());
            }
            using (var z = ZipFile.OpenRead(Path.Combine(lib, "~ TO SORT ~", "Synty - POLYGON Generic.zip")))
                Assert.Null(z.GetEntry("Requires POLYGON Generic.txt"));
            Assert.True(File.Exists(Path.Combine(lib, "_ToDelete", "Imported downloads", "POLYGON Xmas", "POLYGON_Xmas_ICON.png")));
            Assert.False(File.Exists(pkg));
            Assert.True(File.Exists(Path.Combine(dl, "tax return.pdf")));
            Assert.True(Directory.Exists(dl));
            Assert.Empty(Directory.GetFiles(Path.Combine(lib, "~ TO SORT ~"), "*.partial"));

            var ops = new FileOps(paths);
            var batch = ops.UndoableBatches().Single().Batch;
            Assert.Empty(ops.Undo(batch));
            Assert.True(File.Exists(pkg));
            Assert.True(File.Exists(Path.Combine(dl, "POLYGON_Generic_SourceFiles_v3.zip")));

            // Importing again finds the zips already there and leaves the downloads alone.
            var again = AssetLibrarian.Core.Import.SyntyImport.Plan(dl, paths);
            Assert.Empty(again.Plan.Moves);
            Assert.Equal(4, again.Plan.Skipped.Count);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Import_takes_pack_zips_from_the_download_script_as_they_are()
    {
        var root = Path.Combine(Path.GetTempPath(), "al-pz-" + Guid.NewGuid().ToString("N"));
        var lib = Path.Combine(root, "lib"); var dl = Path.Combine(root, "dl");
        Directory.CreateDirectory(lib); Directory.CreateDirectory(dl);
        try
        {
            var zipPath = Path.Combine(dl, "Synty - POLYGON_Xmas.zip");
            using (var z = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
            {
                using (var w = new StreamWriter(z.CreateEntry("Synty licence.txt").Open())) w.Write("licence");
                using (var w = new StreamWriter(z.CreateEntry("POLYGON_Xmas_ICON.png").Open())) w.Write("p");
            }
            var paths = new LibraryPaths(lib);
            var ip = AssetLibrarian.Core.Import.SyntyImport.Plan(dl, paths);
            Assert.Equal("~ TO SORT ~/Synty - POLYGON_Xmas.zip", ip.Plan.Moves.Single().To);
            Assert.Empty(ip.PackZips);
            AssetLibrarian.Core.Import.SyntyImport.Apply(ip, paths, DateTime.Now);
            Assert.True(File.Exists(Path.Combine(lib, "~ TO SORT ~", "Synty - POLYGON_Xmas.zip")));
            Assert.False(File.Exists(Path.Combine(lib, "~ TO SORT ~", "Synty licence.txt")));
            Assert.Equal("POLYGON Xmas", PackDetector.NiceName("_Archives/Synty - POLYGON_Xmas.zip").Replace("Synty - ", ""));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Licence_file_inside_a_zip_sets_the_pack_licence_and_is_shown()
    {
        var root = Path.Combine(Path.GetTempPath(), "al-lic-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "FX"));
        try
        {
            using (var z = ZipFile.Open(Path.Combine(root, "FX", "Footsteps.zip"), ZipArchiveMode.Create))
            {
                using (var w = new StreamWriter(z.CreateEntry("Sonniss licence.txt").Open()))
                    w.Write("Asset Librarian licence: Sonniss #GameAudioGDC Bundle licence (v2.0)\r\nAsset Librarian vendor: Sonniss\r\n\r\nsummary");
                z.CreateEntry("Gravel/Step_01.wav");
            }
            var cat = new Scanner(root).Scan(null);
            var pack = cat.Packs.Single(p => p.Key == "FX/Footsteps.zip");
            Assert.Equal("Sonniss", pack.Vendor);
            Assert.Equal("Sonniss #GameAudioGDC Bundle licence (v2.0)", pack.Licence);
            Assert.Equal("FX/Footsteps.zip › Sonniss licence.txt", pack.LicenceFile);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Licence_header_beats_name_guesses() =>
        Assert.Equal(("Kenney", "CC0 1.0"), PackDetector.GuessVendor("POLYGON thing", Array.Empty<string>(),
            "Asset Librarian vendor: Kenney\nAsset Librarian licence: CC0 1.0\n"));
}

public class CatalogueSyncReworkTests
{
    [Fact]
    public async Task Folder_push_keeps_the_other_folders_on_the_branch()
    {
        var gh = new FakeGitHub();
        var sync = new AssetLibrarian.Core.Sync.GitHubSync("o", "r", "catalogue", "t", gh);
        await sync.PushAsync(new() { ["libraries/A/x.csv"] = "a", ["projects/G/README.md"] = "g", ["README.md"] = "i" }, "m");
        var r = await sync.PushAsync(new() { ["libraries/A/y.csv"] = "a2", ["README.md"] = "i2" }, "m", folders: new[] { "libraries/A/" });
        Assert.True(r.Changed);
        // Read back what the branch now holds through a third push that changes nothing.
        var again = await sync.PushAsync(new() { ["libraries/A/y.csv"] = "a2", ["README.md"] = "i2" }, "m", folders: new[] { "libraries/A/" });
        Assert.False(again.Changed);
        var whole = await sync.PushAsync(new() { ["libraries/A/y.csv"] = "a2", ["README.md"] = "i2", ["projects/G/README.md"] = "g" }, "m");
        Assert.False(whole.Changed); // projects/G was kept, libraries/A/x.csv went
    }

    [Theory]
    [InlineData("[core]\n\tbare = false\n[remote \"origin\"]\n\turl = https://github.com/Someone/my-game.git\n\tfetch = +refs/heads/*", "Someone/my-game")]
    [InlineData("[remote \"origin\"]\n  url = git@github.com:someone/Game_2.git\n", "someone/Game_2")]
    [InlineData("[remote \"origin\"]\n  url = https://gitlab.com/a/b.git\n", null)]
    public void Finds_the_projects_GitHub_repo(string config, string? expected) =>
        Assert.Equal(expected, AssetLibrarian.Core.Sync.GitRemote.Parse(config));

    [Fact]
    public void Plan_sends_libraries_to_master_and_projects_to_their_own_repo()
    {
        var s = new AppSettings { GitHubOwner = "me", GitHubRepo = "asset-catalogue" };
        var lib = new Dictionary<string, string> { ["summary.md"] = "x" };
        var own = new ProjectEntry { Name = "My Game", CatalogueRepo = "me/my-game" };
        var none = new ProjectEntry { Name = "Jam" };
        var off = new ProjectEntry { Name = "Old", InCatalogue = false };
        var plan = AssetLibrarian.Core.Sync.CatalogueTargets.Plan(s, new[] { ("Main library", lib) },
            new[] { (own, new Dictionary<string, string> { ["README.md"] = "g" }), (none, new Dictionary<string, string> { ["README.md"] = "j" }), (off, new Dictionary<string, string>()) });
        Assert.Equal(2, plan.Count);
        var master = plan.Single(p => p.Repo == "asset-catalogue");
        Assert.Contains("libraries/Main-library/summary.md", master.Files.Keys);
        Assert.Contains("projects/Jam/README.md", master.Files.Keys);
        Assert.Contains("README.md", master.Files.Keys);
        // Left-out and own-repo projects are not in the master upload, and it owns all of projects/, so old copies go.
        Assert.DoesNotContain(master.Files.Keys, k => k.StartsWith("projects/Old/") || k.StartsWith("projects/My-Game/"));
        Assert.Equal(new[] { "libraries/", "projects/" }, master.Folders);
        var game = plan.Single(p => p.Repo == "my-game");
        Assert.Null(game.Folders);
        Assert.Equal("me", game.Owner);
        // No master repo set: only the project with its own repo is uploaded.
        Assert.Single(AssetLibrarian.Core.Sync.CatalogueTargets.Plan(new AppSettings(), new[] { ("Main library", lib) }, new[] { (own, new Dictionary<string, string>()) }));
    }

    [Fact]
    public async Task WhoAmI_reads_the_token_owner_and_master_repo_is_optional()
    {
        var (login, problem) = await new AssetLibrarian.Core.Sync.GitHubSync("", "", "catalogue", "t", new FakeGitHub()).WhoAmIAsync();
        Assert.Equal("me", login); Assert.Null(problem);
        // No master repo: only projects with their own repo are planned, with the libraries left out.
        var s = new AppSettings { GitHubOwner = "me" };
        var plan = AssetLibrarian.Core.Sync.CatalogueTargets.Plan(s, new[] { ("Main", new Dictionary<string, string> { ["a"] = "b" }) },
            new[] { (new ProjectEntry { Name = "G", CatalogueRepo = "me/g" }, new Dictionary<string, string> { ["README.md"] = "x" }) });
        Assert.Equal("g", Assert.Single(plan).Repo);
    }
}

public class CreditTagTests
{
    [Fact]
    public void Author_and_vendor_tags_follow_the_pack_fields()
    {
        var t = AssetLibrarian.Core.Model.Tags.WithCredits(new[] { "Style/Low poly", "Vendor/Yughues" }, "yughues", "OpenGameArt");
        Assert.Equal(new[] { "Style/Low poly", "Author/Yughues", "Vendor/OpenGameArt" }, t);
        Assert.Equal(new[] { "Author/Kenney", "Vendor/Kenney.nl" }, AssetLibrarian.Core.Model.Tags.WithCredits(new string[0], "Kenney", "https://www.kenney.nl/assets"));
        Assert.Empty(AssetLibrarian.Core.Model.Tags.WithCredits(new[] { "Author/Old" }, "Unknown", " "));
    }
}

public class FormatChoiceTests
{
    private static AssetLibrarian.Core.Import.ReviewEntry E(string path, AssetKind kind = AssetKind.Model) =>
        new() { Path = path, Inner = path, Kind = kind, Role = AssetLibrarian.Core.Import.EntryRole.Asset, Include = true };

    [Fact]
    public void Keep_only_one_format_unticks_the_copies_and_their_mtl()
    {
        var list = new List<AssetLibrarian.Core.Import.ReviewEntry>
        {
            E("FBX/Crate-00.FBX"), E("OBJ/Crate-00.obj"), E("OBJ/Crate-00.mtl", AssetKind.Material),
            E("FBX/Barrel.fbx"), E("OBJ/Barrel.obj"), E("OBJ/Lamp.obj"), E("Textures/Crate-00.png", AssetKind.Texture),
        };
        var f = AssetLibrarian.Core.Import.FormatChoice.Formats(list);
        Assert.Equal(new[] { (".fbx", 2), (".obj", 2) }, f);
        Assert.Equal(3, AssetLibrarian.Core.Import.FormatChoice.KeepOnly(list, ".fbx"));
        Assert.Equal(new[] { "FBX/Crate-00.FBX", "FBX/Barrel.fbx", "OBJ/Lamp.obj", "Textures/Crate-00.png" }, list.Where(e => e.Include).Select(e => e.Path));
        Assert.Equal("Models", AssetLibrarian.Core.Import.FormatChoice.Section(list[0]));
    }
}

public class VariantSuggestTests
{
    [Fact]
    public void Similar_names_in_the_same_pack_score_high()
    {
        AssetRecord R(string n, string pack = "p") => new() { Id = n, Name = n, Path = "3D/" + n, PackKey = pack };
        var main = R("Book_Closed_Red.fbx");
        var s = AssetLibrarian.Core.Organising.VariantSuggest.Suggest(main, new[] { R("Book_Open_Red.fbx"), R("Lamp.fbx"), R("Book_Closed_Red.fbx", "q") });
        Assert.Equal("Book_Open_Red.fbx", s[0].Asset.Name);
        Assert.DoesNotContain(s, x => x.Asset.Name == "Lamp.fbx");
    }
}
