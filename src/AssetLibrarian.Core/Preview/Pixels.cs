namespace AssetLibrarian.Core.Preview;

/// <summary>A plain 32-bit BGRA image (premultiplied alpha not used). The app turns these into on-screen bitmaps.</summary>
public sealed class Pixels
{
    public Pixels(int width, int height)
    {
        Width = width; Height = height;
        Data = new uint[width * height];
    }

    public int Width { get; }
    public int Height { get; }
    /// <summary>One uint per pixel: 0xAARRGGBB (BGRA in little-endian memory).</summary>
    public uint[] Data { get; }

    private uint? _average;
    /// <summary>The image's average colour: used when a model has a texture but no UV coordinates to place it.</summary>
    public uint Average => _average ??= Avg();
    private uint Avg()
    {
        if (Data.Length == 0) return 0xFF808080;
        long r = 0, g = 0, b = 0; int n = 0;
        int step = Math.Max(1, Data.Length / 65536);
        for (int i = 0; i < Data.Length; i += step) { var c = Data[i]; r += (c >> 16) & 0xFF; g += (c >> 8) & 0xFF; b += c & 0xFF; n++; }
        return 0xFF000000 | (uint)(r / n) << 16 | (uint)(g / n) << 8 | (uint)(b / n);
    }

    public uint Sample(float u, float v)
    {
        // Wrap (textures tile), nearest neighbour: Synty-style palette atlases need hard edges.
        u -= MathF.Floor(u); v -= MathF.Floor(v);
        int x = Math.Clamp((int)(u * Width), 0, Width - 1);
        int y = Math.Clamp((int)((1 - v) * Height), 0, Height - 1);
        return Data[y * Width + x];
    }
}

/// <summary>Decodes TGA and DDS (which the UI toolkit can't) into <see cref="Pixels"/> using Pfim.</summary>
public static class TextureDecoder
{
    public static Pixels? DecodeTgaOrDds(string path)
    {
        using var image = Pfim.Pfimage.FromFile(path);
        if (image.Compressed) image.Decompress();
        var px = new Pixels(image.Width, image.Height);
        var d = image.Data;
        int stride = image.Stride;
        for (int y = 0; y < image.Height; y++)
        {
            int row = y * stride;
            for (int x = 0; x < image.Width; x++)
            {
                uint c;
                switch (image.Format)
                {
                    case Pfim.ImageFormat.Rgba32:
                        { int i = row + x * 4; c = (uint)(d[i + 3] << 24 | d[i + 2] << 16 | d[i + 1] << 8 | d[i]); break; }
                    case Pfim.ImageFormat.Rgb24:
                        { int i = row + x * 3; c = 0xFF000000u | (uint)(d[i + 2] << 16 | d[i + 1] << 8 | d[i]); break; }
                    case Pfim.ImageFormat.Rgb8:
                        { byte g = d[row + x]; c = 0xFF000000u | (uint)(g << 16 | g << 8 | g); break; }
                    case Pfim.ImageFormat.R5g6b5:
                        {
                            int i = row + x * 2; int v = d[i] | d[i + 1] << 8;
                            int r = (v >> 11 & 31) * 255 / 31, g = (v >> 5 & 63) * 255 / 63, b = (v & 31) * 255 / 31;
                            c = 0xFF000000u | (uint)(r << 16 | g << 8 | b); break;
                        }
                    case Pfim.ImageFormat.R5g5b5:
                    case Pfim.ImageFormat.R5g5b5a1:
                        {
                            int i = row + x * 2; int v = d[i] | d[i + 1] << 8;
                            int r = (v >> 10 & 31) * 255 / 31, g = (v >> 5 & 31) * 255 / 31, b = (v & 31) * 255 / 31;
                            c = 0xFF000000u | (uint)(r << 16 | g << 8 | b); break;
                        }
                    default:
                        return null;
                }
                px.Data[y * px.Width + x] = c;
            }
        }
        return px;
    }
}
