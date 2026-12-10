using System.Buffers.Binary;

namespace AssetLibrarian.Core.Preview;

/// <summary>Reads an image's width and height from its file header (PNG, JPEG), without decoding the pixels.</summary>
public static class ImageSize
{
    public static (int Width, int Height)? Read(string path)
    {
        try { using var fs = File.OpenRead(path); return Read(fs); }
        catch (IOException) { return null; }
    }

    public static (int Width, int Height)? Read(Stream s)
    {
        var head = new byte[24];
        if (s.Read(head, 0, 24) < 24) return null;
        // PNG: signature, then the IHDR chunk with width and height (big-endian).
        if (head[0] == 0x89 && head[1] == 'P' && head[2] == 'N' && head[3] == 'G')
            return (BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(16)), BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(20)));
        if (head[0] != 0xFF || head[1] != 0xD8) return null;
        // JPEG: walk the segments to the first start-of-frame marker.
        s.Position = 2;
        var b = new byte[7];
        while (s.Read(b, 0, 4) == 4)
        {
            if (b[0] != 0xFF) return null;
            int marker = b[1], length = b[2] << 8 | b[3];
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                if (s.Read(b, 0, 5) < 5) return null;
                return (b[3] << 8 | b[4], b[1] << 8 | b[2]);
            }
            if (length < 2) return null;
            s.Position += length - 2;
        }
        return null;
    }
}
