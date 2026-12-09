using System.Text.RegularExpressions;
using AssetLibrarian.Core.Model;

namespace AssetLibrarian.Core.Organising;

/// <summary>
/// Suggests "Broad/Specific" tags from a file's name, folders and pack name. Only suggestions: the person refines them.
/// </summary>
public static class TagSuggester
{
    // (word pattern, tag). Order matters only for readability; every match is added.
    private static readonly (Regex Pattern, string Tag)[] Rules = Build(new (string, string)[]
    {
        ("car|sedan|hatchback|coupe|suv|ute|pickup", "Vehicle/Car"), ("truck|lorry", "Vehicle/Truck"), ("bus", "Vehicle/Bus"),
        ("motorbike|motorcycle|scooter|bike", "Vehicle/Bike"), ("boat|ship|yacht|canoe", "Vehicle/Boat"), ("plane|jet|aircraft|helicopter|heli", "Vehicle/Aircraft"),
        ("quad ?bike|atv", "Vehicle/Quad bike"), ("wheel|tyre|tire", "Vehicle/Part"),
        ("tree|pine|oak|palm|birch", "Nature/Tree"), ("bush|shrub|hedge", "Nature/Bush"), ("rock|stone|boulder|cliff", "Nature/Rock"),
        ("grass|flower|plant|fern|weed", "Nature/Plant"), ("mushroom|fungus|shroom", "Nature/Mushroom"), ("terrain|landscape|ground|tile", "Environment/Terrain"),
        ("water|river|lake|ocean|wave", "Environment/Water"), ("sky|skybox|cloud", "Environment/Sky"),
        ("house|building|shop|store|apartment|warehouse", "Building"), ("wall|floor|roof|door|window|stair", "Building/Part"),
        ("fence|gate", "Prop/Fence"), ("chair|table|sofa|couch|bed|desk|shelf|cabinet", "Prop/Furniture"),
        ("bottle|potion|flask|jar|cup|mug|glass", "Prop/Container"), ("scroll|book|paper|letter|note|map", "Prop/Paper"),
        ("crate|box|barrel|chest", "Prop/Container"), ("lamp|light|lantern|torch|candle", "Prop/Light"), ("sign|billboard|poster", "Prop/Sign"),
        ("food|apple|bread|pizza|burger|cake|candy|pumpkin", "Prop/Food"), ("present|gift", "Prop/Gift"),
        ("gun|pistol|rifle|shotgun|smg|uzi|revolver", "Weapon/Gun"), ("water ?gun|super ?soaker|squirt", "Weapon/Water gun"),
        ("sword|knife|axe|dagger|bat|club|machete", "Weapon/Melee"), ("rpg|rocket|launcher|grenade|bomb|explosive", "Weapon/Explosive"),
        ("character|man|woman|boy|girl|npc|zombie|elf|santa|human", "Character"), ("dog|cat|bird|horse|cow|pig|deer|reindeer|animal", "Character/Animal"),
        ("xmas|christmas|santa|elf|reindeer|snowman|holiday", "Season/Christmas"), ("halloween|pumpkin|ghost|skeleton|witch", "Season/Halloween"),
        ("easter|egg|bunny", "Season/Easter"), ("snow|ice|winter|frost", "Season/Winter"),
        ("footstep|step|walk|run", "Sound/Footsteps"), ("gunshot|shot|reload|weapon", "Sound/Weapon"), ("explosion|blast|boom", "Sound/Explosion"),
        ("door|creak|knock", "Sound/Door"), ("ambience|ambient|atmos|room ?tone", "Sound/Ambience"), ("ui|click|button|menu|beep", "Sound/UI"),
        ("impact|hit|punch|thud", "Sound/Impact"), ("voice|vocal|scream|shout|laugh", "Sound/Voice"), ("music|loop|track|song", "Sound/Music"),
        ("car|engine|vehicle|horn|tyre", "Sound/Vehicle"), ("rain|wind|thunder|storm", "Sound/Weather"),
        ("particle|vfx|fx|smoke|fire|spark|explosion", "Effect"), ("ui|icon|button|hud|cursor", "UI"),
    });

    private static (Regex, string)[] Build((string Words, string Tag)[] rules) =>
        rules.Select(r => (new Regex(@"(?<![a-z])(?:" + r.Words + @")(?:s|es)?(?![a-z])", RegexOptions.IgnoreCase | RegexOptions.Compiled), r.Tag)).ToArray();

    /// <summary>Suggested tags for one asset. Sound tags only for audio, other tags only for non-audio.</summary>
    public static List<string> Suggest(AssetRecord a, string? packName = null)
    {
        var text = Words((a.InnerPath ?? a.Path) + " " + packName);
        bool audio = a.Kind == AssetKind.Audio;
        var tags = new List<string>();
        foreach (var (pattern, tag) in Rules)
        {
            bool soundTag = tag.StartsWith("Sound/");
            if (soundTag != audio && !tag.StartsWith("Season/")) continue;
            if (pattern.IsMatch(text) && !tags.Contains(tag)) tags.Add(tag);
        }
        if (Regex.IsMatch(text, @"\b(?:low ?poly|polygon|simple)\b", RegexOptions.IgnoreCase) && !audio) tags.Add("Style/Low poly");
        if (packName != null && Regex.IsMatch(packName, @"synty|polygon", RegexOptions.IgnoreCase)) tags.Add("Author/Synty");
        // A broad tag is implied by its sub-tag, so drop "Building" when "Building/Part" is there.
        return tags.Where(t => !tags.Any(o => o.StartsWith(t + "/", StringComparison.OrdinalIgnoreCase))).ToList();
    }

    /// <summary>Splits CamelCase, snake_case and paths into plain words so "SM_Prop_PotionBottle_01" reads "SM Prop Potion Bottle 01".</summary>
    internal static string Words(string s)
    {
        s = Regex.Replace(s, @"([a-z])([A-Z])", "$1 $2");
        return Regex.Replace(s, @"[_\-./\\]+|\d+", " ");
    }
}
