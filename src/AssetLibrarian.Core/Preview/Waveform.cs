using System.Buffers.Binary;
using System.Text;

namespace AssetLibrarian.Core.Preview;

/// <summary>Reads peak levels from a PCM/float WAV for drawing a waveform. Only samples a slice per column, so big files stay fast.</summary>
public static class Waveform
{
    public static float[]? Peaks(string path, int columns)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var br = new BinaryReader(fs);
        if (fs.Length < 44 || Encoding.ASCII.GetString(br.ReadBytes(4)) != "RIFF") return null;
        br.ReadUInt32();
        if (Encoding.ASCII.GetString(br.ReadBytes(4)) != "WAVE") return null;

        int format = 0, channels = 0, bits = 0, blockAlign = 0;
        long dataStart = -1, dataLen = 0;
        while (fs.Position + 8 <= fs.Length)
        {
            var id = Encoding.ASCII.GetString(br.ReadBytes(4));
            long size = br.ReadUInt32();
            long next = fs.Position + size + (size & 1);
            if (id == "fmt ")
            {
                format = br.ReadUInt16(); channels = br.ReadUInt16(); br.ReadUInt32(); br.ReadUInt32();
                blockAlign = br.ReadUInt16(); bits = br.ReadUInt16();
                if (format == 0xFFFE && size >= 40) { br.ReadBytes(8); format = br.ReadUInt16(); } // WAVE_FORMAT_EXTENSIBLE
            }
            else if (id == "data") { dataStart = fs.Position; dataLen = Math.Min(size, fs.Length - fs.Position); break; }
            fs.Position = next;
        }
        if (dataStart < 0 || blockAlign == 0 || channels == 0) return null;
        bool isFloat = format == 3;
        if (!(format == 1 || isFloat) || bits is not (8 or 16 or 24 or 32)) return null;

        long frames = dataLen / blockAlign;
        var peaks = new float[columns];
        const int framesPerProbe = 2048;
        var buf = new byte[framesPerProbe * blockAlign];
        int bytesPerSample = bits / 8;
        for (int c = 0; c < columns; c++)
        {
            long startFrame = frames * c / columns;
            long endFrame = Math.Min(frames, frames * (c + 1) / columns);
            long count = Math.Min(framesPerProbe, endFrame - startFrame);
            if (count <= 0) continue;
            fs.Position = dataStart + startFrame * blockAlign;
            int read = fs.Read(buf, 0, (int)(count * blockAlign));
            float peak = 0;
            for (int off = 0; off + bytesPerSample <= read; off += bytesPerSample)
            {
                var s = buf.AsSpan(off);
                float v = bits switch
                {
                    8 => (s[0] - 128) / 128f,
                    16 => BinaryPrimitives.ReadInt16LittleEndian(s) / 32768f,
                    24 => ((s[0] | s[1] << 8 | (sbyte)s[2] << 16)) / 8388608f,
                    32 when isFloat => BinaryPrimitives.ReadSingleLittleEndian(s),
                    _ => BinaryPrimitives.ReadInt32LittleEndian(s) / 2147483648f,
                };
                peak = Math.Max(peak, Math.Abs(v));
            }
            peaks[c] = Math.Min(1f, peak);
        }
        return peaks;
    }

    /// <summary>Draws peaks as a centred waveform.</summary>
    public static Pixels Render(float[] peaks, int width, int height, uint colour = 0xFF4FC3F7, uint background = 0xFF1E1E1E)
    {
        var px = new Pixels(width, height);
        Array.Fill(px.Data, background);
        int mid = height / 2;
        for (int x = 0; x < width; x++)
        {
            float p = peaks.Length == 0 ? 0 : peaks[Math.Min(peaks.Length - 1, x * peaks.Length / width)];
            int h = Math.Max(1, (int)(p * (height / 2 - 2)));
            for (int y = mid - h; y <= mid + h; y++) px.Data[y * width + x] = colour;
        }
        for (int x = 0; x < width; x++) px.Data[mid * width + x] = colour;
        return px;
    }
}
