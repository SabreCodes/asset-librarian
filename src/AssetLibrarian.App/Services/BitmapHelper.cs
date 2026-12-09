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

    /// <summary>Image file to raw pixels, for texturing model previews.</summary>
    public static Pixels? LoadPixels(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".tga" or ".dds") return TextureDecoder.DecodeTgaOrDds(path);
        using var fs = File.OpenRead(path);
        using var bmp = Bitmap.DecodeToWidth(fs, 512, BitmapInterpolationMode.None);
        var w = bmp.PixelSize.Width; var h = bmp.PixelSize.Height;
        var px = new Pixels(w, h);
        var handle = GCHandle.Alloc(px.Data, GCHandleType.Pinned);
        try { bmp.CopyPixels(new PixelRect(0, 0, w, h), handle.AddrOfPinnedObject(), w * h * 4, w * 4); }
        finally { handle.Free(); }
        // Skia may give RGBA on some platforms; Bgra8888 is the default on Windows and Linux desktop.
        if (bmp.Format is { } f && f == PixelFormat.Rgba8888)
            for (int i = 0; i < px.Data.Length; i++) { var c = px.Data[i]; px.Data[i] = (c & 0xFF00FF00) | (c & 0xFF) << 16 | (c >> 16 & 0xFF); }
        return px;
    }
}
