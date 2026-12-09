using System.Text.RegularExpressions;

namespace AssetLibrarian.Core.Import;

/// <summary>A name the readme suggests as the pack's author, with why.</summary>
public sealed record AuthorCandidate(string Name, int Score, string Why);

/// <summary>What the text files in a pack say about its licence, author and where it came from.
/// Everything here is a suggestion shown in the import review: the user confirms or corrects it.</summary>
public sealed class ReadmeFindings
{
    /// <summary>A licence label from <see cref="Organising.LicenceStore.Templates"/>, or null.</summary>
    public string? Licence { get; set; }
    /// <summary>The words that gave the licence away, e.g. "CC0 1.0 Universal (CC0 1.0)".</summary>
    public string? LicenceQuote { get; set; }
    /// <summary>Archive path of the text file the licence was found in.</summary>
    public string? LicenceFile { get; set; }
    /// <summary>Set when the text names terms that don't allow commercial use or changes (NC, ND, personal use only).</summary>
    public string? Warning { get; set; }
    /// <summary>Extra note, e.g. a licence version that wasn't stated.</summary>
    public string? Note { get; set; }
    public List<AuthorCandidate> Authors { get; } = new();
    /// <summary>Sites or stores the text mentions (OpenGameArt, itch.io, Unity Asset Store...).</summary>
    public List<string> Sites { get; } = new();
    public bool Any => Licence != null || Warning != null || Authors.Count > 0 || Sites.Count > 0;
}

/// <summary>Reads readme / credits / licence text files for licence declarations, author names and source sites.</summary>
public static partial class ReadmeScanner
{
    /// <summary>Text files worth reading: small .txt/.md files, readmes and credits first.</summary>
    public static bool IsCandidate(string path, long size) =>
        size > 0 && size < 100_000 && Path.GetExtension(path).ToLowerInvariant() is ".txt" or ".md" or ".nfo" or "";

    public static int Priority(string path)
    {
        var n = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
        return n.Contains("licen") ? 0 : n.Contains("readme") || n.Contains("read me") || n.Contains("read_me") ? 1
             : n.Contains("credit") || n.Contains("author") || n.Contains("about") || n.Contains("info") ? 2 : 3;
    }

    private sealed record LicenceRule(Regex Pattern, string? Label, string? Warning, string? Note = null);

    // Order matters: the restrictive variants first, so "CC BY-NC" isn't read as "CC BY".
    private static readonly LicenceRule[] Rules =
    {
        new(new(@"\bCC[\s-]*BY[\s-]*(?:SA[\s-]*)?NC\b|\bCC[\s-]*BY[\s-]*NC|Attribution[\s-]+Non[\s-]?Commercial|creativecommons\.org/licenses/by-nc|\bnon[\s-]?commercial\s+(?:use\s+)?only\b|\bpersonal\s+use\s+only\b|\bnot\s+(?:to\s+be\s+used\s+)?for\s+commercial\b|\bno\s+commercial\s+use\b",
            RegexOptions.IgnoreCase), null, "These terms don't allow commercial use, so they're not usable in a game you'll sell."),
        new(new(@"\bCC[\s-]*BY[\s-]*(?:SA[\s-]*)?ND\b|NoDerivatives|NoDerivs|creativecommons\.org/licenses/by-nd", RegexOptions.IgnoreCase),
            null, "These terms don't allow changes (no derivatives): you can't edit, recolour or combine the assets."),
        new(new(@"\bCC[\s-]?0\b|Creative\s+Commons\s+Zero|creativecommons\.org/publicdomain/zero|Public\s+Domain\s+Dedication", RegexOptions.IgnoreCase), "CC0 (public domain)", null),
        new(new(@"(?:\bCC[\s-]*BY[\s-]*SA|Attribution[\s-]+Share[\s-]?Alike|creativecommons\.org/licenses/by-sa/)[\s/-]*(?:v(?:ersion)?\s*)?3\.0", RegexOptions.IgnoreCase), "CC BY-SA 3.0 (credit, share alike)", null),
        new(new(@"\bCC[\s-]*BY[\s-]*SA\b|Attribution[\s-]+Share[\s-]?Alike|creativecommons\.org/licenses/by-sa/", RegexOptions.IgnoreCase), "CC BY-SA 4.0 (credit, share alike)", null),
        new(new(@"(?:\bCC[\s-]*BY|Creative\s+Commons\s+Attribution|creativecommons\.org/licenses/by/)[\s/-]*(?:v(?:ersion)?\s*)?3\.0", RegexOptions.IgnoreCase), "CC BY 3.0 (credit needed)", null),
        new(new(@"\bCC[\s-]*BY\b(?![\s-]*(?:SA|NC|ND))|Creative\s+Commons\s+Attribution\b(?![\s-]*(?:Share|Non|No))|creativecommons\.org/licenses/by/", RegexOptions.IgnoreCase), "CC BY 4.0 (credit needed)", null),
        new(new(@"\bOGA[\s-]?BY\b", RegexOptions.IgnoreCase), null, null,
            "It says OGA-BY (OpenGameArt's attribution licence: commercial use allowed, credit needed). The app doesn't ship that text, so pick the licence file or confirm it as a custom licence."),
        new(new(@"\bMIT\s+Licen[cs]e\b", RegexOptions.IgnoreCase), "MIT", null),
        new(new(@"Unity\s+Asset\s+Store|assetstore\.unity\.com", RegexOptions.IgnoreCase), "Unity Asset Store EULA", null),
        new(new(@"\bfab\.com\b", RegexOptions.IgnoreCase), "Fab licence", null),
        new(new(@"\bsyntystore\.com\b|Synty\s+Studios", RegexOptions.IgnoreCase), "Synty EULA", null),
    };

    private static readonly (string Key, string Site)[] SiteWords =
    {
        ("opengameart", "OpenGameArt"), ("itch.io", "itch.io"), ("deviantart", "DeviantArt"), ("sharecg", "ShareCG"),
        ("kenney", "Kenney"), ("quaternius", "Quaternius"), ("polyhaven", "Poly Haven"), ("poly haven", "Poly Haven"),
        ("ambientcg", "ambientCG"), ("sketchfab", "Sketchfab"), ("cgtrader", "CGTrader"), ("turbosquid", "TurboSquid"),
        ("assetstore.unity", "Unity Asset Store"), ("unity asset store", "Unity Asset Store"), ("fab.com", "Fab"),
        ("syntystore", "Synty Store"), ("artstation", "ArtStation"), ("sonniss", "Sonniss"), ("freesound", "Freesound"),
        ("gumroad", "Gumroad"), ("patreon", "Patreon"), ("cgbookcase", "cgbookcase"), ("textures.com", "Textures.com"),
    };

    private static readonly HashSet<string> NotNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "me", "us", "the", "a", "an", "my", "our", "you", "your", "them", "him", "her", "unknown", "creative", "commons",
        "attribution", "license", "licence", "public", "domain", "law", "permission", "this", "it", "using", "with", "www",
        "http", "https", "com", "org", "net", "all", "rights", "reserved", "users", "user", "en", "art", "pages",
    };

    private static readonly (Regex Pattern, int Score, string Why)[] AuthorRules =
    {
        (new(@"\b(?i:provided|created|made|modell?ed|designed|sculpted|textured|drawn|painted|composed|recorded)\s+(?i:by)[:\s]+@?([A-Z][\w.\-]*(?:[ \t][A-Z][\w.\-]*){0,2})", RegexOptions.Compiled), 3, "\"{verb} by {name}\""),
        (new(@"(?im)^\s*(?:author|artist|creator|made by|by)\s*[:\-]\s*@?([^\r\n,;()<>|]{2,40}?)\s*$", RegexOptions.Compiled), 3, "named as the author"),
        (new(@"(?:©|\(c\)|copyright)\s*(?:\d{4}(?:\s*[-–]\s*\d{4})?)?\s*,?\s*(?:by\s+)?@?([A-Z][\w.\-]*(?:[ \t][A-Z][\w.\-]*){0,2})", RegexOptions.IgnoreCase | RegexOptions.Compiled), 3, "copyright holder"),
        (new(@"(?:OpenGameArt|ShareCG|itch\.io|DeviantArt|ArtStation|Sketchfab|Patreon|Twitter|YouTube)(?:\.com|\.org)?[^\r\n()]{0,20}\(@?([\w.\-]{2,30})\)", RegexOptions.IgnoreCase | RegexOptions.Compiled), 2, "account name on {site}"),
        (new(@"\b(?:account|profile|username|user\s*name)\b[^\r\n()]{0,40}\(@?([\w.\-]{2,30})\)", RegexOptions.IgnoreCase | RegexOptions.Compiled), 2, "account name"),
        (new(@"\b([\w-]{2,30})\.deviantart\.com", RegexOptions.IgnoreCase | RegexOptions.Compiled), 2, "DeviantArt address"),
        (new(@"opengameart\.org/users/([\w-]{2,30})", RegexOptions.IgnoreCase | RegexOptions.Compiled), 2, "OpenGameArt address"),
        (new(@"\b([\w-]{2,30})\.itch\.io", RegexOptions.IgnoreCase | RegexOptions.Compiled), 2, "itch.io address"),
        (new(@"artstation\.com/(?!marketplace|artwork|search)([\w-]{2,30})", RegexOptions.IgnoreCase | RegexOptions.Compiled), 1, "ArtStation address"),
        (new(@"(?:twitter|x)\.com/@?([\w]{2,30})", RegexOptions.IgnoreCase | RegexOptions.Compiled), 1, "Twitter/X address"),
    };

    /// <summary>
    /// The warning for terms in <paramref name="text"/> that don't allow commercial use or changes (NC, ND, personal use
    /// only), or null when it names none of those.
    /// </summary>
    public static string? RestrictionIn(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        foreach (var rule in Rules)
            if (rule.Warning != null && rule.Pattern.IsMatch(text)) return rule.Warning;
        return null;
    }

    /// <summary>Reads the given files (archive path, text), most likely first.</summary>
    public static ReadmeFindings Scan(IEnumerable<(string Path, string Text)> files)
    {
        var f = new ReadmeFindings();
        var scores = new Dictionary<string, (string Name, int Score, string Why)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, raw) in files.OrderBy(x => Priority(x.Path)))
        {
            var text = raw.Replace("\r\n", "\n");
            if (f.Licence == null && f.Warning == null)
            {
                foreach (var rule in Rules)
                {
                    var m = rule.Pattern.Match(text);
                    if (!m.Success) continue;
                    if (rule.Warning != null) f.Warning = rule.Warning;
                    if (rule.Note != null) f.Note ??= rule.Note;
                    if (rule.Label == null && rule.Warning == null) continue; // a note only: keep looking for a licence
                    f.Licence = rule.Label;
                    f.LicenceQuote = LineAround(text, m.Index);
                    f.LicenceFile = path;
                    if (rule.Label == "CC BY 4.0 (credit needed)" && !Regex.IsMatch(m.Value + text.Substring(m.Index + m.Length, Math.Min(12, text.Length - m.Index - m.Length)), @"4\.0"))
                        f.Note = "The version isn't stated, so CC BY 4.0 is picked. Check the pack's page if it matters.";
                    if (rule.Label == "CC BY-SA 4.0 (credit, share alike)" && !Regex.IsMatch(text, @"4\.0"))
                        f.Note = "The version isn't stated, so CC BY-SA 4.0 is picked. Check the pack's page if it matters.";
                    break;
                }
            }
            foreach (var (pattern, score, why) in AuthorRules)
            {
                foreach (Match m in pattern.Matches(text))
                {
                    var name = Clean(m.Groups[1].Value);
                    if (name == null) continue;
                    var site = SiteWords.FirstOrDefault(s => m.Value.Contains(s.Key, StringComparison.OrdinalIgnoreCase)).Site ?? "a site";
                    var verb = Regex.Match(m.Value, @"^\w+").Value;
                    var reason = why.Replace("{verb}", verb.Length > 0 ? char.ToUpperInvariant(verb[0]) + verb[1..] : verb).Replace("{name}", name).Replace("{site}", site);
                    scores[name] = scores.TryGetValue(name, out var have) ? (have.Name, have.Score + score, have.Why) : (name, score, reason);
                }
            }
            var lower = text.ToLowerInvariant();
            foreach (var (key, site) in SiteWords)
                if (lower.Contains(key) && !f.Sites.Contains(site)) f.Sites.Add(site);
        }
        f.Authors.AddRange(scores.Values.OrderByDescending(s => s.Score).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .Select(s => new AuthorCandidate(s.Name, s.Score, s.Why)).Take(6));
        return f;
    }

    /// <summary>
    /// Names the user chose before win: a candidate that's an alias (e.g. "yughues", chosen as "Nobiax" last time)
    /// counts for the chosen name, which moves to the top. The other names stay in the list to pick from.
    /// </summary>
    public static void ApplyAliases(ReadmeFindings f, IReadOnlyDictionary<string, string> aliases)
    {
        if (f.Authors.Count == 0 || aliases.Count == 0) return;
        var chosen = f.Authors.Select(a => aliases.TryGetValue(a.Name, out var to) ? to : null).FirstOrDefault(n => n != null);
        if (chosen == null) return;
        var via = f.Authors.Where(a => aliases.TryGetValue(a.Name, out var to) && to.Equals(chosen, StringComparison.OrdinalIgnoreCase)
                                       && !a.Name.Equals(chosen, StringComparison.OrdinalIgnoreCase)).Select(a => a.Name).ToList();
        var have = f.Authors.FirstOrDefault(a => a.Name.Equals(chosen, StringComparison.OrdinalIgnoreCase));
        var top = new AuthorCandidate(have?.Name ?? chosen, f.Authors.Max(a => a.Score) + 1,
            via.Count > 0 ? $"you chose this name before for {string.Join(", ", via)}" : "you chose this name before");
        var rest = f.Authors.Where(a => !a.Name.Equals(chosen, StringComparison.OrdinalIgnoreCase)).ToList();
        f.Authors.Clear();
        f.Authors.Add(top);
        f.Authors.AddRange(rest);
    }

    /// <summary>
    /// What to remember after the user settles on <paramref name="chosen"/>: every other name the readme offered
    /// becomes an alias of it. Returns nothing when the readme found only the chosen name.
    /// </summary>
    public static IEnumerable<(string Alias, string Chosen)> AliasesFor(ReadmeFindings? f, string chosen)
    {
        if (f == null || string.IsNullOrWhiteSpace(chosen) || chosen == "Unknown") yield break;
        if (!f.Authors.Any(a => a.Name.Equals(chosen, StringComparison.OrdinalIgnoreCase))) yield break; // typed a new name: not enough to link them
        foreach (var a in f.Authors.Where(a => !a.Name.Equals(chosen, StringComparison.OrdinalIgnoreCase)))
            yield return (a.Name, chosen);
    }

    private static string? Clean(string s)
    {
        s = s.Trim().Trim('.', ',', ':', ';', '!', '"', '\'', '-', '_', '@', ')', '(');
        if (s.Length < 2 || s.Length > 40) return null;
        if (s.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => NotNames.Contains(w))) return null;
        if (NotNames.Contains(s.Split(' ')[0])) return null;
        if (Regex.IsMatch(s, @"^\d+$")) return null;
        return s;
    }

    private static string LineAround(string text, int index)
    {
        int start = text.LastIndexOf('\n', Math.Max(0, index - 1)) + 1;
        int end = text.IndexOf('\n', index);
        var line = text[start..(end < 0 ? text.Length : end)].Trim();
        return line.Length > 160 ? line[..160] + "…" : line;
    }
}
