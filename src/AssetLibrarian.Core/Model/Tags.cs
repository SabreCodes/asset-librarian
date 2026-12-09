namespace AssetLibrarian.Core.Model;

/// <summary>
/// Tags are free text with optional sub-tags written "Broad/Specific" (e.g. "Vehicle/Car", "Nature/Tree/Pine").
/// Searching for a broad tag also finds everything under it.
/// </summary>
public static class Tags
{
    public static string Normalise(string tag)
    {
        var parts = tag.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Length == 0 ? p : char.ToUpperInvariant(p[0]) + p[1..]);
        return string.Join('/', parts);
    }

    /// <summary>"Vehicle/Car" matches "vehicle", "Vehicle/Car" and "car"; not "Vehicle/Car/Wheel" asked as "Vehicle/Bus".</summary>
    public static bool Matches(string tag, string query)
    {
        query = query.Trim().Trim('/');
        if (query.Length == 0) return false;
        if (tag.Equals(query, StringComparison.OrdinalIgnoreCase)) return true;
        if (tag.StartsWith(query + "/", StringComparison.OrdinalIgnoreCase)) return true;
        return !query.Contains('/') && tag.Split('/').Any(p => p.Equals(query, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Sets a pack's credit tags: "Author/&lt;who made it&gt;" and "Vendor/&lt;where it came from&gt;" (e.g. Author/Yughues,
    /// Vendor/OpenGameArt). Any older Author/ and Vendor/ tags are replaced; the other tags are kept.
    /// </summary>
    public static List<string> WithCredits(IEnumerable<string> tags, string? author, string? origin)
    {
        var list = tags.Where(t => !t.StartsWith("Author/", StringComparison.OrdinalIgnoreCase) && !t.StartsWith("Vendor/", StringComparison.OrdinalIgnoreCase)).ToList();
        if (!string.IsNullOrWhiteSpace(author) && author.Trim() != "Unknown") list.Add(Normalise("Author/" + author.Trim().Replace('/', '-')));
        if (SiteName(origin) is { } site) list.Add(Normalise("Vendor/" + site.Replace('/', '-')));
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>"OpenGameArt" stays as it is; a link becomes its site ("https://www.kenney.nl/x" → "kenney.nl").</summary>
    public static string? SiteName(string? origin)
    {
        if (string.IsNullOrWhiteSpace(origin)) return null;
        origin = origin.Trim();
        if (Uri.TryCreate(origin, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https"))
            return u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host[4..] : u.Host;
        return origin;
    }

    /// <summary>Parses "Vehicle/Car, Christmas" into a tidy, de-duplicated list.</summary>
    public static List<string> Parse(string text) =>
        text.Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Normalise).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}
