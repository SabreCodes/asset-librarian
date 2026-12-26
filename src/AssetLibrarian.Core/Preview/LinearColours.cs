using System.Text;
using System.Text.RegularExpressions;

namespace AssetLibrarian.Core.Preview;

/// <summary>
/// Material colours in glTF files, and in the FBX and .mtl files Blender writes, are linear light values. Shown as they
/// are, they come out far too dark (a barn red of 0.20 is really 0.49 on screen), so the preview converts them first.
/// Other programs write the colour as you see it, and that's left alone.
/// </summary>
public static class LinearColours
{
    private static readonly Regex BlenderMtl = new(@"^#\s*Blender\b.*\bMTL File", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private const int HeadBytes = 64 * 1024;

    /// <summary>True when the model's material colours are linear and need <see cref="ToScreen"/>.</summary>
    public static bool UsedBy(string modelPath)
    {
        try
        {
            return Path.GetExtension(modelPath).ToLowerInvariant() switch
            {
                ".gltf" or ".glb" => true,
                ".fbx" => Head(modelPath).Contains("Blender (stable FBX IO)", StringComparison.Ordinal),
                ".obj" => MtlOf(modelPath) is { } mtl && Head(mtl).Split('\n').Take(5).Any(l => BlenderMtl.IsMatch(l.Trim())),
                _ => false,
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    /// <summary>One linear colour channel (0-1) as a screen (sRGB) value.</summary>
    public static float ToScreen(float c) =>
        c <= 0 ? 0 : c >= 1 ? 1 : c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1 / 2.4f) - 0.055f;

    /// <summary>The .mtl an .obj names ("mtllib Barn.mtl"), else the one with the same name beside it.</summary>
    private static string? MtlOf(string obj)
    {
        var folder = Path.GetDirectoryName(obj) ?? "";
        foreach (var raw in Head(obj).Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith("mtllib ", StringComparison.OrdinalIgnoreCase)) continue;
            var named = Path.Combine(folder, line[7..].Trim().Replace('\\', '/'));
            if (File.Exists(named)) return named;
            break;
        }
        var same = Path.ChangeExtension(obj, ".mtl");
        return File.Exists(same) ? same : null;
    }

    private static string Head(string path)
    {
        using var fs = File.OpenRead(path);
        var buf = new byte[(int)Math.Min(HeadBytes, fs.Length)];
        int n = fs.ReadAtLeast(buf, buf.Length, throwOnEndOfStream: false);
        return Encoding.UTF8.GetString(buf, 0, n);
    }
}
