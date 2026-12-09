using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AssetLibrarian.Core.Model;

namespace AssetLibrarian.Core.Scanning;

/// <summary>Result of reading a file's bytes once.</summary>
public sealed class ContentInfo
{
    public string? Sha256;
    public List<string>? Guids;
    public List<string>? ReferencedFiles;
    public int? Width, Height;
    public double? Duration;
    public int? SampleRate, Channels;
}

/// <summary>
/// Reads a stream once and pulls out everything useful: content hash, image size, audio length,
/// Unity GUID references (for YAML assets) and texture names mentioned inside FBX files.
/// </summary>
public static partial class ContentInspector
{
    private const int HeaderBytes = 64 * 1024;
    private const int MaxTextScanBytes = 48 * 1024 * 1024;

    private static readonly HashSet<string> YamlExtensions = new(StringComparer.OrdinalIgnoreCase)
    { ".mat", ".prefab", ".unity", ".controller", ".overrideController", ".asset", ".anim", ".meta", ".playable", ".mask", ".terrainlayer", ".mixer" };

    /// <summary>Pass extension ".any" when the real type isn't known yet (entries in .unitypackages): it's sniffed from the bytes.</summary>
    public static ContentInfo Inspect(Stream stream, string extension, bool computeHash = true)
    {
        var info = new ContentInfo();
        using var sha = computeHash ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
        var header = new byte[HeaderBytes];
        int headerLen = stream.ReadAtLeast(header, HeaderBytes, throwOnEndOfStream: false);
        sha?.AppendData(header, 0, headerLen);

        if (extension == ".any") extension = Sniff(header.AsSpan(0, headerLen));
        bool wantText = NeedsFullRead(extension);

        MemoryStream? text = null;
        if (wantText) { text = new MemoryStream(); text.Write(header, 0, headerLen); }
        if (sha != null || text != null)
        {
            var buf = new byte[1 << 20];
            int n;
            while ((n = stream.Read(buf, 0, buf.Length)) > 0)
            {
                sha?.AppendData(buf, 0, n);
                if (text != null && text.Length < MaxTextScanBytes) text.Write(buf, 0, (int)Math.Min(n, MaxTextScanBytes - text.Length));
            }
        }
        if (sha != null) info.Sha256 = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();

        var head = header.AsSpan(0, headerLen);
        ReadImageSize(head, extension, info);
        if (extension.Equals(".wav", StringComparison.OrdinalIgnoreCase)) ReadWavInfo(head, info);

        if (text != null && text.Length > 0)
        {
            var s = Encoding.Latin1.GetString(text.GetBuffer(), 0, (int)text.Length);
            if (YamlExtensions.Contains(extension))
            {
                var guids = GuidRef().Matches(s).Select(m => m.Groups[1].Value.ToLowerInvariant()).Distinct().ToList();
                if (guids.Count > 0) info.Guids = guids;
            }
            else
            {
                var files = TextureRef().Matches(s)
                    .Select(m => System.IO.Path.GetFileName(m.Value.Replace('\\', '/')).Trim())
                    .Where(f => f.Length > 4)
                    .Distinct(StringComparer.OrdinalIgnoreCase).Take(64).ToList();
                if (files.Count > 0) info.ReferencedFiles = files;
            }
        }
        return info;
    }

    /// <summary>Guess a file type from its first bytes.</summary>
    internal static string Sniff(ReadOnlySpan<byte> h)
    {
        if (h.Length >= 8 && h[0] == 0x89 && h[1] == 'P' && h[2] == 'N' && h[3] == 'G') return ".png";
        if (h.Length >= 3 && h[0] == 0xFF && h[1] == 0xD8) return ".jpg";
        if (h.Length >= 12 && h[0] == 'R' && h[1] == 'I' && h[2] == 'F' && h[3] == 'F' && h[8] == 'W' && h[9] == 'A') return ".wav";
        if (h.Length >= 4 && h[0] == 'D' && h[1] == 'D' && h[2] == 'S' && h[3] == ' ') return ".dds";
        if (h.Length >= 5 && h[0] == '%' && h[1] == 'Y' && h[2] == 'A' && h[3] == 'M' && h[4] == 'L') return ".asset";
        if (h.Length >= 7 && Encoding.ASCII.GetString(h[..7]) == "Kaydara") return ".fbx";
        if (h.Length >= 30 && Encoding.ASCII.GetString(h[..Math.Min(200, h.Length)]).Contains("FBXHeaderExtension")) return ".fbx";
        return ".bin";
    }

    public static ContentInfo InspectFile(string fullPath, bool computeHash)
    {
        using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        var ext = System.IO.Path.GetExtension(fullPath);
        if (!computeHash && !NeedsFullRead(ext))
        {
            // Only the header matters for these, don't read a 200 MB WAV just to get its length.
            var header = new byte[HeaderBytes];
            int len = fs.ReadAtLeast(header, HeaderBytes, throwOnEndOfStream: false);
            var info = new ContentInfo();
            ReadImageSize(header.AsSpan(0, len), ext, info);
            if (ext.Equals(".wav", StringComparison.OrdinalIgnoreCase)) ReadWavInfo(header.AsSpan(0, len), info);
            return info;
        }
        return Inspect(fs, ext, computeHash);
    }

    private static bool NeedsFullRead(string ext) =>
        YamlExtensions.Contains(ext) || ext.Equals(".fbx", StringComparison.OrdinalIgnoreCase) || ext.Equals(".obj", StringComparison.OrdinalIgnoreCase)
        || ext.Equals(".mtl", StringComparison.OrdinalIgnoreCase) || ext.Equals(".gltf", StringComparison.OrdinalIgnoreCase);

    /// <summary>Hash of size + first and last 64 KB. Cheap first pass for finding duplicates.</summary>
    public static string QuickHash(string fullPath)
    {
        using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var len = fs.Length;
        sha.AppendData(BitConverter.GetBytes(len));
        var buf = new byte[HeaderBytes];
        int n = fs.ReadAtLeast(buf, buf.Length, throwOnEndOfStream: false);
        sha.AppendData(buf, 0, n);
        if (len > HeaderBytes * 2)
        {
            fs.Seek(-HeaderBytes, SeekOrigin.End);
            n = fs.ReadAtLeast(buf, buf.Length, throwOnEndOfStream: false);
            sha.AppendData(buf, 0, n);
        }
        return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
    }

    public static string FullHash(string fullPath)
    {
        using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }

    internal static void ReadImageSize(ReadOnlySpan<byte> h, string ext, ContentInfo info)
    {
        try
        {
            switch (ext.ToLowerInvariant())
            {
                case ".png" when h.Length >= 24 && h[0] == 0x89 && h[1] == (byte)'P':
                    info.Width = BinaryPrimitives.ReadInt32BigEndian(h[16..]);
                    info.Height = BinaryPrimitives.ReadInt32BigEndian(h[20..]);
                    break;
                case ".tga" when h.Length >= 18:
                    info.Width = BinaryPrimitives.ReadUInt16LittleEndian(h[12..]);
                    info.Height = BinaryPrimitives.ReadUInt16LittleEndian(h[14..]);
                    break;
                case ".bmp" when h.Length >= 26 && h[0] == 'B' && h[1] == 'M':
                    info.Width = BinaryPrimitives.ReadInt32LittleEndian(h[18..]);
                    info.Height = Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(h[22..]));
                    break;
                case ".dds" when h.Length >= 20:
                    info.Height = BinaryPrimitives.ReadInt32LittleEndian(h[12..]);
                    info.Width = BinaryPrimitives.ReadInt32LittleEndian(h[16..]);
                    break;
                case ".jpg" or ".jpeg":
                    ReadJpegSize(h, info);
                    break;
            }
        }
        catch (ArgumentOutOfRangeException) { /* truncated header, leave size unknown */ }
    }

    private static void ReadJpegSize(ReadOnlySpan<byte> h, ContentInfo info)
    {
        int i = 2;
        while (i + 9 < h.Length)
        {
            if (h[i] != 0xFF) { i++; continue; }
            byte marker = h[i + 1];
            if (marker is >= 0xC0 and <= 0xCF && marker != 0xC4 && marker != 0xC8 && marker != 0xCC)
            {
                info.Height = BinaryPrimitives.ReadUInt16BigEndian(h[(i + 5)..]);
                info.Width = BinaryPrimitives.ReadUInt16BigEndian(h[(i + 7)..]);
                return;
            }
            int segLen = BinaryPrimitives.ReadUInt16BigEndian(h[(i + 2)..]);
            i += 2 + segLen;
        }
    }

    internal static void ReadWavInfo(ReadOnlySpan<byte> h, ContentInfo info)
    {
        if (h.Length < 12 || h[0] != 'R' || h[1] != 'I' || h[2] != 'F' || h[3] != 'F') return;
        int pos = 12;
        int byteRate = 0;
        while (pos + 8 <= h.Length)
        {
            var id = Encoding.ASCII.GetString(h.Slice(pos, 4));
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(h[(pos + 4)..]);
            if (id == "fmt " && pos + 24 <= h.Length)
            {
                info.Channels = BinaryPrimitives.ReadUInt16LittleEndian(h[(pos + 10)..]);
                info.SampleRate = BinaryPrimitives.ReadInt32LittleEndian(h[(pos + 12)..]);
                byteRate = BinaryPrimitives.ReadInt32LittleEndian(h[(pos + 16)..]);
            }
            else if (id == "data")
            {
                if (byteRate > 0) info.Duration = Math.Round((double)size / byteRate, 3);
                return;
            }
            pos += 8 + (int)size + (int)(size & 1);
        }
    }

    [GeneratedRegex(@"guid:\s*([0-9a-fA-F]{32})")]
    private static partial Regex GuidRef();

    [GeneratedRegex(@"[A-Za-z0-9_\-\.\\/: ]{1,200}\.(?:png|tga|jpg|jpeg|psd|tif|tiff|bmp|dds|exr)", RegexOptions.IgnoreCase)]
    private static partial Regex TextureRef();
}
