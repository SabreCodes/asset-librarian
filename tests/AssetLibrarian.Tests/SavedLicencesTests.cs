using System.IO.Compression;
using System.Net;
using System.Text;
using AssetLibrarian.Core.Import;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using AssetLibrarian.Core.Projects;
using Xunit;

namespace AssetLibrarian.Tests;

/// <summary>Tools > Licences from a web page: saved verbatim and dated, never overwritten, restrictions only from the user's ticks.</summary>
/// <summary>Runs alone: SavedLicences keeps the library being worked on in one shared field (ByName looks there), and imports
/// in other test classes switch it, so in parallel a test could read another test's library.</summary>
[CollectionDefinition(nameof(SavedLicencesTests), DisableParallelization = true)]
public class SavedLicencesCollection { }

[Collection(nameof(SavedLicencesTests))]
public class SavedLicencesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "al-saved-" + Guid.NewGuid().ToString("N"));
    private readonly LibraryPaths _paths;
    private static readonly Uri Url = new("https://example.com/licence");
    private static readonly DateTime Day1 = new(2026, 12, 12, 9, 30, 0);
    private static readonly DateTime Day2 = new(2027, 3, 1, 10, 0, 0);

    public SavedLicencesTests() { Directory.CreateDirectory(_root); _paths = new LibraryPaths(_root); }
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private static string LongTerms(string extra = "") =>
        "Example Asset Licence. " + string.Join(" ", Enumerable.Repeat("You may use these assets in your projects under these terms.", 20)) + " " + extra;

    private sealed class Stub(HttpStatusCode code, string type, byte[] body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var r = new HttpResponseMessage(code) { RequestMessage = request, Content = new ByteArrayContent(body) };
            r.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(type);
            return Task.FromResult(r);
        }
    }

    private static Task<LicenceFetch> Fetch(HttpStatusCode code, string type, string body) =>
        SavedLicences.FetchAsync(Url, CancellationToken.None, new HttpClient(new Stub(code, type, Encoding.UTF8.GetBytes(body))));

    private SavedLicence Save(string name, string text, bool notCommercial = false)
    {
        var index = SavedLicences.Load(_paths);
        return SavedLicences.Create(_paths, index, name, Url, new LicenceSource("pasted by you", SavedLicences.CleanText(text)), notCommercial, false, false, Day1);
    }

    private string Zip(string rel, params (string Path, string Text)[] files)
    {
        var full = Path.Combine(_root, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        using var z = ZipFile.Open(full, ZipArchiveMode.Create);
        foreach (var (p, t) in files) { using var w = new StreamWriter(z.CreateEntry(p).Open()); w.Write(t); }
        return full;
    }

    [Fact]
    public void Page_text_keeps_the_words_and_drops_scripts_and_tags()
    {
        var text = SavedLicences.HtmlToText("<html><head><title>x</title><script>var a='hidden';</script></head><body><nav>Home</nav>" +
                                            "<h1>Terms &amp; Conditions</h1><p>You may <b>use</b> it.</p><ul><li>One</li><li>Two</li></ul><style>.a{}</style></body></html>");
        Assert.Contains("Home", text);                 // menus are kept, nothing guessed away
        Assert.Contains("Terms & Conditions", text);
        Assert.Contains("You may use it.", text);
        Assert.Contains("• One", text);
        Assert.DoesNotContain("hidden", text);
        Assert.DoesNotContain("<", text);
    }

    [Fact]
    public async Task Reading_a_page_gives_its_text()
    {
        var got = await Fetch(HttpStatusCode.OK, "text/html", $"<html><body><p>{LongTerms()}</p></body></html>");
        Assert.Null(got.Problem);
        Assert.Contains("Example Asset Licence.", got.Source!.Text);
        Assert.Contains("example.com", got.Source.How);
    }

    [Fact]
    public async Task A_site_that_refuses_says_so_and_offers_paste()
    {
        var got = await Fetch(HttpStatusCode.Forbidden, "text/html", "no");
        Assert.Null(got.Source);
        Assert.Contains("403", got.Problem);
        Assert.Contains("Ctrl+A", got.Problem);
    }

    [Fact]
    public async Task A_javascript_only_page_is_not_saved_as_empty()
    {
        var got = await Fetch(HttpStatusCode.OK, "text/html", "<html><body><div id=root></div><noscript>You need to enable JavaScript to run this app.</noscript><script>app()</script></body></html>");
        Assert.Null(got.Source);
        Assert.Contains("JavaScript", got.Problem);
    }

    [Fact]
    public async Task A_pdf_is_kept_byte_for_byte()
    {
        var pdf = Encoding.ASCII.GetBytes("%PDF-1.4 fake");
        var got = await SavedLicences.FetchAsync(Url, CancellationToken.None, new HttpClient(new Stub(HttpStatusCode.OK, "application/pdf", pdf)));
        Assert.Equal(pdf, got.Source!.Bytes);
        var l = SavedLicences.Create(_paths, SavedLicences.Load(_paths), "PDF terms", Url, got.Source, false, false, false, Day1);
        Assert.EndsWith(".pdf", l.Snapshots[0].File);
        Assert.Equal(pdf, File.ReadAllBytes(_paths.Full(l.Snapshots[0].File)));
    }

    [Fact]
    public void Saving_writes_a_dated_verbatim_copy_in_Licenses_and_offers_it_on_import()
    {
        var terms = LongTerms("Credit is appreciated.");
        var l = Save("Example licence", terms);
        var snap = l.Snapshots.Single();
        Assert.StartsWith("_Licenses/Example licence (saved 2026-12-12)", snap.File);
        var written = File.ReadAllText(_paths.Full(snap.File));
        Assert.StartsWith(SavedLicences.HeaderStart + "Example licence", written);
        Assert.Contains("Web page: https://example.com/licence", written);
        Assert.Equal(SavedLicences.CleanText(terms), SavedLicences.BodyOf(written)); // the text, exactly
        Assert.Contains("Example licence", SavedLicences.ImportChoices(_paths, SavedLicences.Load(_paths)));
    }

    [Fact]
    public void Built_in_and_repeated_names_are_refused()
    {
        Save("Example licence", LongTerms());
        var index = SavedLicences.Load(_paths);
        Assert.NotNull(SavedLicences.NameProblem(index, "CC0 (public domain)"));
        Assert.NotNull(SavedLicences.NameProblem(index, "example LICENCE"));
        Assert.NotNull(SavedLicences.NameProblem(index, " "));
        Assert.Null(SavedLicences.NameProblem(index, "Another licence"));
    }

    [Fact]
    public void Check_for_changes_adds_a_new_copy_and_never_touches_the_old_one()
    {
        var l = Save("Example licence", LongTerms());
        var index = SavedLicences.Load(_paths);
        l = SavedLicences.ByName(index, "Example licence")!;
        var first = l.Snapshots[0].File;
        var before = File.ReadAllBytes(_paths.Full(first));

        Assert.False(SavedLicences.AddIfChanged(_paths, index, l, new LicenceSource("read", SavedLicences.CleanText(LongTerms())), Day2));
        Assert.Single(l.Snapshots);
        Assert.Equal(Day2, l.LastChecked);

        Assert.True(SavedLicences.AddIfChanged(_paths, index, l, new LicenceSource("read", SavedLicences.CleanText(LongTerms("New clause."))), Day2));
        Assert.Equal(2, l.Snapshots.Count);
        Assert.Contains("(saved 2027-03-01)", l.Snapshots[1].File);
        Assert.Equal(before, File.ReadAllBytes(_paths.Full(first)));
        Assert.Equal(l.Snapshots[1].File, "_Licenses/" + SavedLicences.LatestCopy(_paths, l)!.Value.Name);
    }

    [Fact]
    public void Restrictions_come_only_from_the_users_ticks()
    {
        var text = LongTerms("Non-commercial use only is not what this is: commercial use is fine.");
        Assert.Contains(SavedLicences.Hints(text), h => h.Restriction == "Not for commercial use"); // a suggestion to read...
        var l = Save("Example licence", text);
        Assert.False(l.NotCommercial);                                                              // ...never a tick
        Assert.Null(l.Warning);

        var pack = new PackInfo { Licence = "Example licence", LicenceFile = l.Snapshots[0].File };
        Assert.Null(ProjectAvailability.Warning(_root, pack));      // words in the page don't turn it red

        var index = SavedLicences.Load(_paths);
        SavedLicences.ByName(index, "Example licence")!.NotCommercial = true;
        SavedLicences.Save(_paths, index);
        Assert.Contains("not for commercial use", ProjectAvailability.Warning(_root, pack));
    }

    [Fact]
    public void Importing_with_a_saved_licence_points_at_its_copy()
    {
        var l = Save("Example licence", LongTerms(), notCommercial: true);
        var cat = new Catalogue();
        var r = PackImporter.Analyse(Zip("in/Trees.zip", ("Trees/Tree.fbx", "fbx")));
        r.Vendor = "Example"; r.Licence = "Example licence"; r.LicenceConfirmed = true;
        Assert.Contains("not for commercial use", BatchSettings.Warning(r));

        var res = PackImporter.Apply(r, cat, _paths, DateTime.Now);
        Assert.Equal(l.Snapshots[0].File, res.Record.LicenceFile);
        Assert.Single(Directory.GetFiles(Path.Combine(_root, "_Licenses")));   // reused, not written again
    }

    [Fact]
    public void Remove_moves_an_unused_licence_to_ToDelete_and_Undo_brings_it_back()
    {
        var l = Save("Example licence", LongTerms());
        var file = l.Snapshots[0].File;
        Assert.Null(SavedLicences.Remove(_paths, new Catalogue(), l, out var batch));
        Assert.False(File.Exists(_paths.Full(file)));
        Assert.Single(Directory.GetFiles(Path.Combine(_root, "_ToDelete", "Removed licences")));
        Assert.Empty(SavedLicences.Listed(_paths, SavedLicences.Load(_paths)));

        Assert.Empty(new FileOps(_paths).Undo(batch!));
        Assert.True(File.Exists(_paths.Full(file)));
        Assert.Single(SavedLicences.Listed(_paths, SavedLicences.Load(_paths)));
    }

    [Fact]
    public void Remove_refuses_a_licence_that_packs_use()
    {
        var l = Save("Example licence", LongTerms());
        var cat = new Catalogue();
        cat.Packs.Add(new PackInfo { Key = "Example/Trees", Name = "Trees", Licence = l.Name, LicenceFile = l.Snapshots[0].File });
        Assert.NotNull(SavedLicences.Remove(_paths, cat, l, out _));
        Assert.True(File.Exists(_paths.Full(l.Snapshots[0].File)));
    }

    [Fact]
    public void Pasted_text_and_addresses_are_checked()
    {
        Assert.NotNull(SavedLicences.FromPaste("  ", Url).Problem);
        Assert.Contains("pasted by you", SavedLicences.FromPaste(LongTerms(), Url).Source!.How);
        Assert.Equal("https://example.com/terms", SavedLicences.ParseUrl("example.com/terms")!.ToString());
        Assert.Null(SavedLicences.ParseUrl("file:///C:/secret.txt"));
        Assert.Null(SavedLicences.ParseUrl("not a url"));
    }
}
