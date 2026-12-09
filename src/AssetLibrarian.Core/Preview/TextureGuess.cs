using System.Text.RegularExpressions;

namespace AssetLibrarian.Core.Preview;

/// <summary>Picks a colour texture for a model whose material doesn't name one (or names one that isn't there).
/// Used for previews only: nothing is saved from a guess.</summary>
public enum MapKind { Colour, Normal, Specular, Roughness, Metallic, Occlusion, Emission, Height, Mask }

public static class TextureGuess
{
    public static bool LooksLikeColour(string fileName) => KindOf(fileName) == MapKind.Colour;

    // Short suffixes that are only clear when written in capitals after the name ("booksN", "booksS", "rock_N").
    private static readonly Regex CapsSuffix = new(@"(?:(?<=[a-z0-9])|[ _.\-])(?<k>N|NRM|NM|S|SPEC|R|M|AO|E|H|D|BC|C)$", RegexOptions.Compiled);
    private static readonly (Regex Pattern, MapKind Kind)[] Words =
    {
        (new(@"normal|_n\b|_nrm|\bnrm\b|nor\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), MapKind.Normal),
        (new(@"spec|gloss", RegexOptions.IgnoreCase | RegexOptions.Compiled), MapKind.Specular),
        (new(@"rough", RegexOptions.IgnoreCase | RegexOptions.Compiled), MapKind.Roughness),
        (new(@"metal", RegexOptions.IgnoreCase | RegexOptions.Compiled), MapKind.Metallic),
        (new(@"_ao(?:map)?\b|aomap|occlusion|ambient", RegexOptions.IgnoreCase | RegexOptions.Compiled), MapKind.Occlusion),
        (new(@"emiss|glow", RegexOptions.IgnoreCase | RegexOptions.Compiled), MapKind.Emission),
        (new(@"height|disp|bump|parallax", RegexOptions.IgnoreCase | RegexOptions.Compiled), MapKind.Height),
        (new(@"mask|_orm\b|_mra\b|_arm\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), MapKind.Mask),
    };

    /// <summary>What a texture is for, from its name: the colour (albedo/diffuse) or one of the other maps.</summary>
    public static MapKind KindOf(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var caps = CapsSuffix.Match(stem);
        if (caps.Success)
            return caps.Groups["k"].Value switch
            {
                "N" or "NRM" or "NM" => MapKind.Normal,
                "S" or "SPEC" => MapKind.Specular,
                "R" => MapKind.Roughness,
                "M" => MapKind.Metallic,
                "AO" => MapKind.Occlusion,
                "E" => MapKind.Emission,
                "H" => MapKind.Height,
                _ => MapKind.Colour, // D, BC, C: diffuse / base colour
            };
        foreach (var (pattern, kind) in Words)
            if (pattern.IsMatch(stem)) return kind;
        return MapKind.Colour;
    }

    /// <summary>
    /// A normal map looks lavender-blue (most pixels near RGB 128,128,255). Used to catch normal maps whose name says nothing.
    /// </summary>
    public static bool LooksLikeNormalMap(Pixels px)
    {
        if (px.Data.Length == 0) return false;
        long n = 0, hits = 0;
        int step = Math.Max(1, px.Data.Length / 4096);
        for (int i = 0; i < px.Data.Length; i += step)
        {
            uint c = px.Data[i];
            int r = (int)((c >> 16) & 255), g = (int)((c >> 8) & 255), b = (int)(c & 255);
            n++;
            if (b > 180 && r is > 70 and < 190 && g is > 70 and < 190) hits++;
        }
        return hits * 10 >= n * 8; // 80% of the samples
    }

    public static string Describe(MapKind k) => k switch
    {
        MapKind.Normal => "normal map",
        MapKind.Specular => "specular map",
        MapKind.Roughness => "roughness map",
        MapKind.Metallic => "metallic map",
        MapKind.Occlusion => "ambient occlusion map",
        MapKind.Emission => "emission map",
        MapKind.Height => "height map",
        MapKind.Mask => "mask map",
        _ => "colour",
    };

    /// <summary>Best colour texture for <paramref name="modelPath"/> out of <paramref name="texturePaths"/> (paths with '/'), or null.</summary>
    public static string? Pick(string modelPath, IEnumerable<string> texturePaths)
    {
        var stem = Norm(Path.GetFileNameWithoutExtension(modelPath));
        var folder = Path.GetDirectoryName(modelPath.Replace('\\', '/'))?.Replace('\\', '/') ?? "";
        var colour = texturePaths.Where(t => LooksLikeColour(Path.GetFileName(t))).ToList();
        if (colour.Count == 0) return null;
        int Score(string t)
        {
            var ts = Norm(Path.GetFileNameWithoutExtension(t));
            int s = 0;
            if (ts == stem) s += 100;
            else if (stem.Length >= 3 && ts.Length >= 3 && (ts.StartsWith(stem) || stem.StartsWith(ts))) s += 60;
            else if (stem.Length >= 3 && ts.Length >= 3 && (ts.Contains(stem) || stem.Contains(ts))) s += 40;
            if (Regex.IsMatch(ts, "diffuse|albedo|basecolor|basecolour|color|colour|_d$|_c$|tex")) s += 10;
            var tf = Path.GetDirectoryName(t.Replace('\\', '/'))?.Replace('\\', '/') ?? "";
            if (tf == folder) s += 5;
            return s;
        }
        // A name match is trusted. Without one, guess only from a handful of textures: with many, a guess is usually wrong.
        var best = colour.OrderByDescending(Score).ThenBy(t => t, StringComparer.OrdinalIgnoreCase).First();
        return Score(best) >= 40 || colour.Count <= 3 ? best : null;
    }

    private static string Norm(string s) => Regex.Replace(s.ToLowerInvariant(), "[^a-z0-9]", "");
}
