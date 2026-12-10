using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using AssetLibrarian.Core.Preview;

namespace AssetLibrarian.App.Services;

public static class BitmapHelper
{
    public static WriteableBitmap ToBitmap(Pixels px)
    {
        var bmp = new WriteableBitmap(new PixelSize(px.Width, px.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        using var fb = bmp.Lock();
        var ints = MemoryMarshal.Cast<uint, int>(px.Data.AsSpan()).ToArray();
        for (int y = 0; y < px.Height; y++)
            Marshal.Copy(ints, y * px.Width, fb.Address + y * fb.RowBytes, px.Width);
        return bmp;
    }

    /// <summary>Loads any image the app can show. PNG/JPG/BMP/GIF/WebP via Skia, TGA/DDS via Pfim.</summary>
    public static Bitmap? Load(string path, int? decodeWidth = null)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".tga" or ".dds")
        {
            var px = TextureDecoder.DecodeTgaOrDds(path);
            return px == null ? null : ToBitmap(px);
        }
        using var fs = File.OpenRead(path);
        return decodeWidth is int w ? Bitmap.DecodeToWidth(fs, w, BitmapInterpolationMode.MediumQuality) : new Bitmap(fs);
    }

    /// <summary>Largest texture side the 3D preview keeps (bigger ones are shrunk, nearest pixel, to save memory).</summary>
    public const int MaxTextureSize = 4096;

    private static Bitmap LoadFullSize(string path)
    {
        // Size from the file header first, so an oversized image is decoded straight at the capped size.
        var size = ImageSize.Read(path);
        if (size is { } sz && (sz.Width > MaxTextureSize || sz.Height > MaxTextureSize))
        {
            int width = sz.Width >= sz.Height ? MaxTextureSize : Math.Max(1, (int)((long)sz.Width * MaxTextureSize / sz.Height));
            using var fs = File.OpenRead(path);
            return Bitmap.DecodeToWidth(fs, width, BitmapInterpolationMode.None);
        }
        Bitmap bmp;
        using (var fs = File.OpenRead(path)) bmp = new Bitmap(fs);
        if (size != null || bmp.PixelSize.Width <= MaxTextureSize && bmp.PixelSize.Height <= MaxTextureSize) return bmp;
        // A format whose header isn't read here (WebP, BMP, GIF) and turned out too big: shrink it.
        int w = bmp.PixelSize.Width >= bmp.PixelSize.Height ? MaxTextureSize
            : Math.Max(1, (int)((long)bmp.PixelSize.Width * MaxTextureSize / bmp.PixelSize.Height));
        bmp.Dispose();
        using var again = File.OpenRead(path);
        return Bitmap.DecodeToWidth(again, w, BitmapInterpolationMode.None);
    }

    /// <summary>Image file to raw pixels, for texturing model previews.</summary>
    public static Pixels? LoadPixels(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".tga" or ".dds") return TextureDecoder.DecodeTgaOrDds(path);
        // Full size (up to MaxTextureSize). Shrinking first loses the small colour squares of a palette atlas (Synty-style):
        // a face whose UVs sit near the edge of a square then picks up the colour next to it.
        using var bmp = LoadFullSize(path);
        var w = bmp.PixelSize.Width; var h = bmp.PixelSize.Height;
        var px = new Pixels(w, h);
        var handle = GCHandle.Alloc(px.Data, GCHandleType.Pinned);
        try { bmp.CopyPixels(new PixelRect(0, 0, w, h), handle.AddrOfPinnedObject(), w * h * 4, w * 4); }
        finally { handle.Free(); }
        // Skia may give RGBA on some platforms; Bgra8888 is the default on Windows and Linux desktop.
        if (bmp.Format is { } f && f == PixelFormat.Rgba8888)
            for (int i = 0; i < px.Data.Length; i++) { var c = px.Data[i]; px.Data[i] = (c & 0xFF00FF00) | (c & 0xFF) << 16 | (c >> 16 & 0xFF); }
        // The preview ignores alpha, so undo premultiplying: a texture with see-through parts keeps its real colours.
        if (bmp.AlphaFormat == AlphaFormat.Premul) Unpremultiply(px.Data);
        return px;
    }

    private static void Unpremultiply(uint[] data)
    {
        for (int i = 0; i < data.Length; i++)
        {
            uint c = data[i], a = c >> 24;
            if (a is 0 or 255) continue;
            uint r = Math.Min(255, ((c >> 16) & 0xFF) * 255 / a), g = Math.Min(255, ((c >> 8) & 0xFF) * 255 / a), b = Math.Min(255, (c & 0xFF) * 255 / a);
            data[i] = a << 24 | r << 16 | g << 8 | b;
        }
    }
}
