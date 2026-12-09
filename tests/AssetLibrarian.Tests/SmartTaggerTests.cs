using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Organising;
using AssetLibrarian.Core.Scanning;
using Xunit;

namespace AssetLibrarian.Tests;

public class SmartTaggerTests
{
    private const string Pack = "3D/Maker/Medieval Village";

    private static AssetRecord A(string path, AssetKind kind, string pack = Pack, params string[] tags) => new()
    {
        Id = path, Path = path, Name = Path.GetFileName(path), Extension = Path.GetExtension(path), Kind = kind,
        PackKey = pack, Tags = tags.ToList(), Size = 100,
    };

    private static Catalogue Cat(params AssetRecord[] assets) => new()
    {
        Assets = assets.ToList(),
        Packs = { new PackInfo { Key = Pack, Name = "Medieval Village", Vendor = "Maker", Origin = "https://itch.io/x" } },
    };

    private static List<string> TagsFor(List<SmartTagSuggestion> plan, AssetRecord a) => plan.Where(s => s.Asset == a).Select(s => s.Tag).ToList();

    [Fact]
    public void Reads_names_prefixes_texture_maps_and_pack_theme()
    {
        var barrel = A(Pack + "/Models/SM_Prop_Barrel_01.fbx", AssetKind.Model);
        var santa = A(Pack + "/Models/SK_Chr_Santa_01.fbx", AssetKind.Model);
        var normal = A(Pack + "/Textures/Rock_Normal.png", AssetKind.Texture);
        var palette = A(Pack + "/Textures/PolygonVillage_Texture_01.png", AssetKind.Texture);
        var pal2 = A(Pack + "/Textures/UniversalColorPalette.png", AssetKind.Texture);
        var plan = SmartTagger.Plan(Cat(barrel, santa, normal, palette, pal2));

        Assert.Contains("Prop/Container", TagsFor(plan, barrel));   // "barrel" beats the broad "Prop" from SM_Prop_
        Assert.DoesNotContain("Prop", TagsFor(plan, barrel));
        Assert.Contains("Character", TagsFor(plan, santa));
        Assert.Contains("Model/Rigged", TagsFor(plan, santa));
        Assert.Contains("Season/Christmas", TagsFor(plan, santa));
        Assert.Contains("Texture/Normal map", TagsFor(plan, normal));
        Assert.Contains("Texture/Colour palette", TagsFor(plan, pal2));
        Assert.All(new[] { barrel, santa, normal }, a => Assert.Contains("Theme/Medieval", TagsFor(plan, a)));
        Assert.Contains("Author/Maker", TagsFor(plan, barrel));
        Assert.Contains("Vendor/Itch.io", TagsFor(plan, barrel));
        Assert.Contains(plan, s => s.Asset == barrel && s.Tag == "Theme/Medieval" && s.Why == "the pack name");
    }

    [Fact]
    public void A_looping_sound_is_a_loop_not_music()
    {
        var door = A("Sounds/Door_Open_Loop.wav", AssetKind.Audio, "Sounds");
        var song = A("Sounds/Music/Town_Loop.wav", AssetKind.Audio, "Sounds");
        var plan = SmartTagger.Plan(Cat(door, song));
        Assert.Contains("Sound/Loop", TagsFor(plan, door));
        Assert.DoesNotContain("Sound/Music", TagsFor(plan, door));
        Assert.Contains("Sound/Music", TagsFor(plan, song));
    }

    [Fact]
    public void Never_suggests_what_is_already_there_or_was_removed()
    {
        var car = A(Pack + "/Car_Red.fbx", AssetKind.Model, Pack, "Vehicle/Car/Red", "Author/Someone Else");
        car.RejectedSmartTags = new() { "Theme/Medieval" };
        var plan = SmartTagger.Plan(Cat(car));
        Assert.DoesNotContain("Vehicle/Car", TagsFor(plan, car));     // a more specific tag is already there
        Assert.DoesNotContain("Theme/Medieval", TagsFor(plan, car));   // the user took it off before
        Assert.DoesNotContain(TagsFor(plan, car), t => t.StartsWith("Author/")); // has its own author: left alone
    }

    [Fact]
    public void Neighbours_fill_in_files_the_rules_cannot_place()
    {
        var files = new[] { "Oak_01", "Pine_02", "Birch_03", "Palm_04" }.Select(n => A($"{Pack}/Foliage/{n}.fbx", AssetKind.Model)).ToList();
        var odd = A(Pack + "/Foliage/SM_Generic_05.fbx", AssetKind.Model);
        files.Add(odd);
        var plan = SmartTagger.Plan(Cat(files.ToArray()));
        Assert.Contains(plan, s => s.Asset == odd && s.Tag == "Nature/Tree" && s.Why.Contains("folder"));
    }

    [Fact]
    public void Readme_themes_need_two_mentions_and_deleted_files_are_skipped()
    {
        var model = A(Pack + "/thing.fbx", AssetKind.Model);
        var readme = A(Pack + "/readme.txt", AssetKind.Document);
        var gone = A(PackDetector.ToDeleteFolder + "/old/Car.fbx", AssetKind.Model, Pack);
        var cat = Cat(model, readme, gone);
        var plan = SmartTagger.Plan(cat, readText: r => r == readme ? "A pirate ship set. Pirate crew included. Works with our sci-fi pack." : null);
        Assert.Contains("Theme/Pirate", TagsFor(plan, model));
        Assert.DoesNotContain("Theme/Sci-fi", TagsFor(plan, model));
        Assert.Empty(TagsFor(plan, gone));
        Assert.Empty(TagsFor(plan, readme));
    }

    [Fact]
    public void Apply_only_adds_and_revert_all_puts_tags_back_exactly()
    {
        var crate = A(Pack + "/Crate.fbx", AssetKind.Model, Pack, "My tag");
        var other = A("Other/Thing.fbx", AssetKind.Model, "Other", "Keep me");
        var cat = Cat(crate, other);
        var before = cat.Assets.Select(a => a.Tags.ToList()).ToList();

        var plan = SmartTagger.Plan(cat);
        int changed = SmartTagger.Apply(plan);
        Assert.True(changed >= 1);
        Assert.Contains("My tag", crate.Tags);
        Assert.Contains("Prop/Container", crate.Tags);
        Assert.Equal(SmartTagger.Current(crate).Count, crate.SmartTags!.Count);
        Assert.True(SmartTagger.Count(cat) > 0);

        // A second run finds nothing new.
        Assert.Empty(SmartTagger.Plan(cat));

        SmartTagger.RevertAll(cat);
        Assert.Equal(before, cat.Assets.Select(a => a.Tags.ToList()).ToList());
        Assert.All(cat.Assets, a => Assert.Null(a.SmartTags));
    }

    [Fact]
    public void Removing_one_smart_tag_sticks()
    {
        var crate = A(Pack + "/Crate.fbx", AssetKind.Model);
        var cat = Cat(crate);
        SmartTagger.Apply(SmartTagger.Plan(cat));
        SmartTagger.Remove(crate, "Theme/Medieval");
        Assert.DoesNotContain("Theme/Medieval", crate.Tags);
        Assert.DoesNotContain("Theme/Medieval", SmartTagger.Current(crate));
        Assert.DoesNotContain(SmartTagger.Plan(cat), s => s.Tag == "Theme/Medieval");
        // A smart tag deleted by hand in the tag box no longer counts as a smart tag.
        crate.Tags.Remove("Prop/Container");
        Assert.DoesNotContain("Prop/Container", SmartTagger.Current(crate));
    }

    [Fact]
    public void Smart_tags_survive_the_catalogue_being_saved_and_loaded()
    {
        var dir = Directory.CreateTempSubdirectory("smarttag").FullName;
        try
        {
            var paths = new LibraryPaths(dir);
            var crate = A(Pack + "/Crate.fbx", AssetKind.Model);
            var cat = Cat(crate);
            SmartTagger.Apply(SmartTagger.Plan(cat));
            SmartTagger.Remove(crate, "Theme/Medieval");
            CatalogueStore.Save(paths, cat);
            var back = CatalogueStore.Load(paths)!.Assets.Single();
            Assert.Equal(crate.SmartTags, back.SmartTags);
            Assert.Equal(new List<string> { "Theme/Medieval" }, back.RejectedSmartTags);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_removed_smart_tag_stays_removed_after_the_file_changes_even_with_no_tags_left()
    {
        var dir = Directory.CreateTempSubdirectory("smarttag").FullName;
        try
        {
            var file = Path.Combine(dir, "Crate.obj");
            File.WriteAllText(file, "o Crate\n");
            var first = new Scanner(dir).Scan(null);
            var crate = first.Assets.Single(a => a.Name == "Crate.obj");
            SmartTagger.Apply(new[] { new SmartTagSuggestion(crate, "Prop/Container", "its name") });
            SmartTagger.Remove(crate, "Prop/Container");
            Assert.Empty(crate.Tags);
            File.WriteAllText(file, "o Crate\nv 0 0 0\n");
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(1));
            var again = new Scanner(dir).Scan(first).Assets.Single(a => a.Name == "Crate.obj");
            Assert.NotSame(crate, again);
            Assert.Equal(new List<string> { "Prop/Container" }, again.RejectedSmartTags);
        }
        finally { Directory.Delete(dir, true); }
    }

    // ---------- the user's own AI service ----------

    private sealed class FakeHandler(Func<HttpRequestMessage, string, (HttpStatusCode, string)> answer) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Seen { get; } = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct);
            Seen.Add((request, body));
            var (code, text) = answer(request, body);
            return new HttpResponseMessage(code) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
        }
    }

    [Fact]
    public void Nothing_is_set_up_by_default()
    {
        Assert.Null(new AppSettings().AiService());
        Assert.Equal("", new AppSettings().AiProvider);
    }

    [Fact]
    public async Task OpenAI_compatible_request_sends_names_only_and_reads_tags()
    {
        var h = new FakeHandler((_, _) => (HttpStatusCode.OK,
            new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["message"] = new JsonObject { ["content"] = "Sure: {\"1\": [\"prop/lantern\", \"Author/X\"], \"2\": []}" } }) }.ToJsonString()));
        var ai = new SmartTagAi(new AiServiceSettings(AiProviders.OpenAiCompatible, "http://localhost:11434/v1", "some-model", null), h);
        var a = A(Pack + "/Models/SM_Generic_01.fbx", AssetKind.Model);
        var b = A(Pack + "/Models/SM_Generic_02.fbx", AssetKind.Model);
        var got = await ai.SuggestAsync(new[] { a, b }, _ => "Medieval Village", new[] { "Prop/Light", "Author/Maker" });

        var (req, body) = Assert.Single(h.Seen);
        Assert.Equal("http://localhost:11434/v1/chat/completions", req.RequestUri!.ToString());
        Assert.Null(req.Headers.Authorization);           // no key entered: none sent
        Assert.Contains("SM_Generic_01.fbx", body);
        Assert.Contains("Prop/Light", body);
        Assert.DoesNotContain("Author/Maker", body);
        var tag = Assert.Single(got);
        Assert.Equal((a, "Prop/Lantern"), (tag.Asset, tag.Tag));
    }

    [Fact]
    public async Task Anthropic_request_uses_its_headers_and_reads_text_blocks()
    {
        var h = new FakeHandler((_, _) => (HttpStatusCode.OK,
            new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "{\"1\": [\"Nature/Rock\"]}" }) }.ToJsonString()));
        var ai = new SmartTagAi(new AiServiceSettings(AiProviders.Anthropic, "", "a-model", "key-123"), h);
        var got = await ai.SuggestAsync(new[] { A(Pack + "/x.fbx", AssetKind.Model) }, _ => "P", Array.Empty<string>());
        var (req, body) = Assert.Single(h.Seen);
        Assert.Equal(AiProviders.AnthropicUrl, req.RequestUri!.ToString());
        Assert.Equal("key-123", req.Headers.GetValues("x-api-key").Single());
        Assert.Equal(AiProviders.AnthropicVersion, req.Headers.GetValues("anthropic-version").Single());
        Assert.DoesNotContain("temperature", body);
        Assert.Equal("Nature/Rock", Assert.Single(got).Tag);
    }

    [Fact]
    public async Task Errors_and_bad_settings_are_explained()
    {
        var h = new FakeHandler((_, _) => (HttpStatusCode.Unauthorized, "{\"error\": {\"message\": \"invalid key\"}}"));
        var ai = new SmartTagAi(new AiServiceSettings(AiProviders.OpenAiCompatible, "https://example.invalid/v1", "m", "k"), h);
        Assert.Contains("invalid key", await ai.TestAsync());
        Assert.NotNull(new AiServiceSettings(AiProviders.OpenAiCompatible, "http://example.com/v1", "m", "k").Problem); // plain http off this PC
        Assert.NotNull(new AiServiceSettings(AiProviders.Anthropic, "", "m", null).Problem);
        Assert.Empty(SmartTagAi.ParseReply("no json here"));
        Assert.Equal(2, SmartTagAi.Requests(SmartTagAi.BatchSize + 1));
    }
}
