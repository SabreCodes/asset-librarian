using System.Text.RegularExpressions;
using AssetLibrarian.Core.Import;
using AssetLibrarian.Core.Model;
using AssetLibrarian.Core.Scanning;

namespace AssetLibrarian.Core.Organising;

/// <summary>One tag Smart Tagging would add to one asset, and why.</summary>
public sealed record SmartTagSuggestion(AssetRecord Asset, string Tag, string Why);

/// <summary>
/// Tools &gt; Smart Tagging. Works out tags for every asset from its name, folders, pack name, the pack's readme,
/// file details and the files around it. It only ever ADDS tags: tags already on an asset are never changed or
/// removed. Each added tag is remembered in <see cref="AssetRecord.SmartTags"/> so it can be shown, removed one at
/// a time, or all reverted at once. A smart tag the user removed is remembered and never suggested again.
/// Only tags change: no file is touched.
/// </summary>
public static class SmartTagger
{
    /// <summary>Kinds that don't get smart tags: code, Unity's own data and text files.</summary>
    private static readonly HashSet<AssetKind> Skipped = new()
    {
        AssetKind.Script, AssetKind.UnityData, AssetKind.Document, AssetKind.Spreadsheet,
    };

    // Unreal/Synty style name prefixes: SM_Prop_Barrel_01, SK_Chr_Santa_01, SM_Veh_Car_01, FX_Fire.
    private static readonly Dictionary<string, string> PrefixWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["prop"] = "Prop", ["props"] = "Prop", ["env"] = "Environment", ["veh"] = "Vehicle", ["vehicle"] = "Vehicle",
        ["wep"] = "Weapon", ["weapon"] = "Weapon", ["chr"] = "Character", ["char"] = "Character", ["character"] = "Character",
        ["bld"] = "Building", ["building"] = "Building", ["item"] = "Prop/Item", ["icon"] = "UI/Icon", ["fx"] = "Effect",
        ["vfx"] = "Effect", ["ui"] = "UI", ["sky"] = "Environment/Sky", ["terrain"] = "Environment/Terrain",
    };

    // Texture map names, matched against the last word of a texture's name (Rock_Normal.png, Car_AO.tga).
    private static readonly (Regex Pattern, string Tag)[] TextureMaps = Words(new (string, string)[]
    {
        ("normal|normalmap|nrm|nor|norm|n", "Texture/Normal map"),
        ("albedo|basecolou?r|diffuse|diff|d|col|colou?r|alb", "Texture/Colour"),
        ("roughness|rough|r", "Texture/Roughness"),
        ("metallic|metal|metalness|metallicsmoothness|ms", "Texture/Metallic"),
        ("ao|occlusion|ambientocclusion", "Texture/AO"),
        ("emissive|emission|emit|glow|e", "Texture/Emissive"),
        ("height|displacement|disp|bump|h", "Texture/Height"),
        ("specular|spec|gloss|glossiness|smoothness", "Texture/Specular"),
        ("mask|opacity|alpha", "Texture/Mask"),
    }, whole: true);

    private static readonly Regex Palette = new(@"(?<![a-z])(?:colou?r ?palett?e|palett?e|atlas|gradient|trim ?sheet)(?![a-z])", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex AnimWords = new(@"(?<![a-z])(idle|walk|run|jump|attack|death|die|dance|sit|crouch|swim|climb|reload|shoot|wave|fall|roll|punch|kick|talk)(?:ing|s)?(?![a-z])",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex Loop = new(@"(?<![a-z])loop(?:ed|ing|s)?(?![a-z])", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Theme and art-style words, read from a pack's name (and its readme when mentioned twice or more).</summary>
    private static readonly (Regex Pattern, string Tag)[] Themes = Words(new (string, string)[]
    {
        ("medieval|castle|knight|kingdom", "Theme/Medieval"), ("fantasy|dungeon|wizard|magic|dragon", "Theme/Fantasy"),
        ("sci ?fi|scifi|space|spaceship|futuristic|cyberpunk|alien|robot", "Theme/Sci-fi"), ("western|cowboy|wild ?west", "Theme/Western"),
        ("city|urban|town|suburb|modern", "Theme/Modern"), ("apocalyp\\w*|wasteland", "Theme/Post-apocalyptic"),
        ("horror|haunted|creepy", "Theme/Horror"), ("pirate", "Theme/Pirate"), ("viking", "Theme/Viking"), ("farm|ranch", "Theme/Farm"),
        ("military|army|soldier|war", "Theme/Military"), ("samurai|ninja", "Theme/Samurai"), ("racing|race ?track", "Theme/Racing"),
        ("pixel ?art|8 ?bit|16 ?bit", "Style/Pixel art"), ("stylized|stylised|toon|cartoon", "Style/Stylised"),
        ("realistic|photoreal\\w*|pbr|photoscan\\w*|scanned", "Style/Realistic"), ("hand ?painted", "Style/Hand-painted"),
        ("low ?poly|polygon", "Style/Low poly"),
    }, whole: false);

    /// <summary>Tags that say what a thing IS (not who made it, its theme or texture map), used to spot untagged files.</summary>
    public static bool IsCategory(string tag) =>
        !(tag.StartsWith("Author/", StringComparison.OrdinalIgnoreCase) || tag.StartsWith("Vendor/", StringComparison.OrdinalIgnoreCase)
          || tag.StartsWith("Theme/", StringComparison.OrdinalIgnoreCase) || tag.StartsWith("Style/", StringComparison.OrdinalIgnoreCase)
          || tag.StartsWith("Season/", StringComparison.OrdinalIgnoreCase) || tag.StartsWith("Texture/", StringComparison.OrdinalIgnoreCase)
          || tag.StartsWith("Model/", StringComparison.OrdinalIgnoreCase) || tag.StartsWith("unreadable", StringComparison.OrdinalIgnoreCase));

    /// <summary>The assets Smart Tagging looks at: everything in the pack (or library) except deleted, licence and app files.</summary>
    public static List<AssetRecord> InScope(Catalogue cat, string? packKey = null) =>
        cat.Assets.Where(a => !PackDetector.InQuarantine(a.Path)
                              && !a.Path.StartsWith(PackDetector.LicensesFolder + "/", StringComparison.OrdinalIgnoreCase)
                              && !a.Path.StartsWith(PackDetector.AppFolder + "/", StringComparison.OrdinalIgnoreCase)
                              && !Skipped.Contains(a.Kind)
                              && (packKey == null || a.PackKey.Equals(packKey, StringComparison.OrdinalIgnoreCase)))
            .ToList();

    /// <summary>
    /// Works out the tags to add, without changing anything. <paramref name="readText"/> returns the text of a
    /// readme-like file in a pack (null to skip readmes, e.g. in tests or when the library drive is offline).
    /// </summary>
    public static List<SmartTagSuggestion> Plan(Catalogue cat, string? packKey = null, Func<AssetRecord, string?>? readText = null)
    {
        var packs = cat.PackIndex();
        var scope = InScope(cat, packKey);
        var result = new List<SmartTagSuggestion>();
        var proposed = new Dictionary<AssetRecord, List<string>>();

        void Add(AssetRecord a, string tag, string why)
        {
            tag = Tags.Normalise(tag);
            if (tag.Length == 0 || !Wanted(a, tag)) return;
            var list = proposed.TryGetValue(a, out var l) ? l : proposed[a] = new();
            if (list.Contains(tag, StringComparer.OrdinalIgnoreCase)) return;
            // A sub-tag already proposed makes its broad tag redundant ("Vehicle" when "Vehicle/Car" is there), and the other way round.
            if (list.Any(t => t.StartsWith(tag + "/", StringComparison.OrdinalIgnoreCase))) return;
            var broader = list.FirstOrDefault(t => tag.StartsWith(t + "/", StringComparison.OrdinalIgnoreCase));
            if (broader != null) { list.Remove(broader); result.RemoveAll(s => s.Asset == a && s.Tag == broader); }
            list.Add(tag);
            result.Add(new SmartTagSuggestion(a, tag, why));
        }

        foreach (var packGroup in scope.GroupBy(a => a.PackKey, StringComparer.OrdinalIgnoreCase))
        {
            var pack = packs.GetValueOrDefault(packGroup.Key);
            var packName = pack?.Name ?? PackDetector.NiceName(packGroup.Key);
            var packThemes = ThemesIn(packName, 1);
            var readmeThemes = new List<string>();
            if (readText != null)
            {
                var text = string.Join("\n", cat.Assets
                    .Where(r => r.PackKey.Equals(packGroup.Key, StringComparison.OrdinalIgnoreCase) && ReadmeScanner.IsCandidate(r.InnerPath ?? r.Path, r.Size)
                                && ReadmeScanner.Priority(r.InnerPath ?? r.Path) is 1 or 2)
                    .Take(5).Select(r => { try { return readText(r); } catch { return null; } }).Where(t => t != null));
                readmeThemes = ThemesIn(text, 2).Except(packThemes).ToList();
            }
            var credits = pack == null ? new List<string>() : Tags.WithCredits(Array.Empty<string>(), pack.Vendor, pack.Origin);

            foreach (var a in packGroup)
            {
                var name = Path.GetFileNameWithoutExtension(a.InnerPath ?? a.Path);
                var nameWords = TagSuggester.Words(name);
                var nameOnly = TagSuggester.Suggest(new AssetRecord { Path = name, Kind = a.Kind });
                // "loop" alone means a looping sound (Sound/Loop below), not music.
                bool loopOnly = a.Kind == AssetKind.Audio && !Regex.IsMatch(TagSuggester.Words(a.InnerPath ?? a.Path), @"(?<![a-z])(?:music|track|song)s?(?![a-z])", RegexOptions.IgnoreCase);
                foreach (var t in nameOnly.Where(t => !(loopOnly && t == "Sound/Music"))) Add(a, t, "its name");
                foreach (var t in TagSuggester.Suggest(a).Except(nameOnly).Where(t => !(loopOnly && t == "Sound/Music"))) Add(a, t, "its folder");
                foreach (var t in TagSuggester.Suggest(new AssetRecord { Path = packName, Kind = a.Kind }).Where(t => t.StartsWith("Season/") || t.StartsWith("Style/")))
                    Add(a, t, "the pack name");

                // SM_Prop_..., SK_Chr_... naming
                var parts = name.Split(new[] { '_', '-', ' ', '.' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && parts[0].Length <= 3 && parts[0].All(char.IsLetter))
                {
                    if (PrefixWords.TryGetValue(parts[1], out var cat1) && a.Kind != AssetKind.Audio) Add(a, cat1, $"the {parts[0]}_{parts[1]} name prefix");
                    if (parts[0].Equals("SK", StringComparison.OrdinalIgnoreCase) && a.Kind == AssetKind.Model) Add(a, "Model/Rigged", "the SK_ (skinned mesh) prefix");
                }
                else if (parts.Length >= 2 && PrefixWords.TryGetValue(parts[0], out var cat0) && a.Kind != AssetKind.Audio && parts[0].Length > 2)
                    Add(a, cat0, "its name");

                if (a.Kind == AssetKind.Texture)
                {
                    var last = parts.Length > 1 ? parts[^1] : "";
                    if (last.All(char.IsDigit) && parts.Length > 2) last = parts[^2];
                    foreach (var (p, tag) in TextureMaps) if (p.IsMatch(last)) { Add(a, tag, "its texture-map name"); break; }
                    if (Palette.IsMatch(nameWords)) Add(a, "Texture/Colour palette", "its name (shared palette or atlas texture)");
                }
                if (a.Kind == AssetKind.Animation || (a.Kind == AssetKind.Model && Regex.IsMatch(name, @"(?<![a-z])anim", RegexOptions.IgnoreCase)))
                {
                    var m = AnimWords.Match(nameWords);
                    Add(a, m.Success ? "Animation/" + Cap(m.Groups[1].Value) : "Animation", "its name");
                }
                if (a.Kind == AssetKind.Audio && Loop.IsMatch(nameWords)) Add(a, "Sound/Loop", "its name");
                if (a.Kind == AssetKind.Font) Add(a, "UI/Font", "file type");

                foreach (var t in packThemes) Add(a, t, "the pack name");
                foreach (var t in readmeThemes) Add(a, t, "the pack's readme");
                foreach (var t in credits)
                {
                    var kind = t.Split('/')[0] + "/";
                    if (!a.Tags.Any(x => x.StartsWith(kind, StringComparison.OrdinalIgnoreCase))) Add(a, t, "the pack's details");
                }
            }
        }

        // Neighbours: a file the rules couldn't place takes the tag most files in its folder share (3 or more, at least 60%).
        foreach (var folder in scope.GroupBy(a => Folder(a), StringComparer.OrdinalIgnoreCase))
        {
            var members = folder.ToList();
            List<string> Categories(AssetRecord a) => a.Tags.Concat(proposed.GetValueOrDefault(a) ?? new()).Where(IsCategory).ToList();
            var tagged = members.Where(a => Categories(a).Count > 0).ToList();
            if (tagged.Count < 3) continue;
            foreach (var kind in members.GroupBy(a => a.Kind == AssetKind.Audio))
            {
                var same = tagged.Where(a => (a.Kind == AssetKind.Audio) == kind.Key).ToList();
                if (same.Count < 3) continue;
                var top = same.SelectMany(a => Categories(a).Distinct(StringComparer.OrdinalIgnoreCase))
                    .GroupBy(t => t, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).First();
                if (top.Count() < Math.Max(3, same.Count * 0.6)) continue;
                foreach (var a in kind.Where(a => Categories(a).Count == 0))
                    Add(a, top.Key, $"most files in its folder are {top.Key}");
            }
        }
        return result;
    }

    /// <summary>Adds the given tags (never removes any). Returns how many files changed.</summary>
    public static int Apply(IEnumerable<SmartTagSuggestion> chosen)
    {
        var changed = new HashSet<AssetRecord>();
        foreach (var s in chosen)
        {
            if (!Wanted(s.Asset, s.Tag)) continue;
            s.Asset.Tags.Add(s.Tag);
            (s.Asset.SmartTags ??= new()).Add(s.Tag);
            changed.Add(s.Asset);
        }
        return changed.Count;
    }

    /// <summary>Smart tags still on the asset (ones the user deleted by hand in the tag box are left out).</summary>
    public static List<string> Current(AssetRecord a) =>
        a.SmartTags == null ? new() : a.SmartTags.Where(t => a.Tags.Contains(t, StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Takes every smart tag back off (the whole library or one pack). Your own tags stay. Returns how many files changed.</summary>
    public static int RevertAll(Catalogue cat, string? packKey = null)
    {
        int n = 0;
        foreach (var a in cat.Assets.Where(a => a.SmartTags is { Count: > 0 } && (packKey == null || a.PackKey.Equals(packKey, StringComparison.OrdinalIgnoreCase))))
        {
            var smart = a.SmartTags!.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (a.Tags.RemoveAll(smart.Contains) > 0) n++;
            a.SmartTags = null;
        }
        return n;
    }

    /// <summary>Removes one smart tag from one asset and remembers not to suggest it there again.</summary>
    public static void Remove(AssetRecord a, string tag)
    {
        a.Tags.RemoveAll(t => t.Equals(tag, StringComparison.OrdinalIgnoreCase));
        a.SmartTags?.RemoveAll(t => t.Equals(tag, StringComparison.OrdinalIgnoreCase));
        if (a.SmartTags is { Count: 0 }) a.SmartTags = null;
        if (!(a.RejectedSmartTags ??= new()).Contains(tag, StringComparer.OrdinalIgnoreCase)) a.RejectedSmartTags.Add(tag);
    }

    /// <summary>How many smart tags are on files in the catalogue (or one pack).</summary>
    public static int Count(Catalogue cat, string? packKey = null) =>
        cat.Assets.Where(a => packKey == null || a.PackKey.Equals(packKey, StringComparison.OrdinalIgnoreCase)).Sum(a => Current(a).Count);

    /// <summary>False when the asset has the tag (or a more specific one under it) already, or the user removed it before.</summary>
    public static bool Wanted(AssetRecord a, string tag) =>
        !a.Tags.Any(t => t.Equals(tag, StringComparison.OrdinalIgnoreCase) || t.StartsWith(tag + "/", StringComparison.OrdinalIgnoreCase))
        && !(a.RejectedSmartTags?.Contains(tag, StringComparer.OrdinalIgnoreCase) ?? false);

    internal static List<string> ThemesIn(string text, int minHits)
    {
        var words = TagSuggester.Words(text);
        return Themes.Where(t => t.Pattern.Matches(words).Count >= minHits).Select(t => t.Tag).Distinct().ToList();
    }

    private static string Folder(AssetRecord a)
    {
        var p = a.InnerPath != null ? a.Path + "::" + a.InnerPath : a.Path;
        int i = p.LastIndexOf('/');
        return i < 0 ? "" : p[..i];
    }

    private static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..].ToLowerInvariant();

    private static (Regex, string)[] Words((string Words, string Tag)[] rules, bool whole) =>
        rules.Select(r => (new Regex(whole ? "^(?:" + r.Words + ")$" : @"(?<![a-z])(?:" + r.Words + @")(?:s|es)?(?![a-z])",
            RegexOptions.IgnoreCase | RegexOptions.Compiled), r.Tag)).ToArray();
}
