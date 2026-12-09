using System.Buffers.Binary;
using System.Text;

namespace AssetLibrarian.Core.Preview;

/// <summary>Small in-memory fixes to binary FBX files so the previewer (Assimp) can read them. Never written to disk.</summary>
public static class FbxPatch
{
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("Kaydara FBX Binary");
    private static readonly byte[] UvName = Encoding.ASCII.GetBytes("LayerElementUV");
    private static readonly byte[] HiddenName = Encoding.ASCII.GetBytes("LayerElementUX"); // same length: no offsets move

    /// <summary>
    /// Renames every UV set after the first (LayerElementUV with index 1 or more) so Assimp skips it. Assimp 4.1 throws away
    /// the whole mesh when a UV set has unmapped (-1) indices, which 3ds Max writes for a half-used second UV channel. The
    /// preview only uses the first UV set, so nothing visible is lost. Returns how many were renamed (0 = not binary FBX).
    /// </summary>
    public static int HideExtraUvSets(byte[] data)
    {
        if (data.Length < 27 || !data.AsSpan(0, Magic.Length).SequenceEqual(Magic)) return 0;
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(23));
        bool wide = version >= 7500;
        int count = 0;
        try { Walk(data, 27, data.Length, wide, ref count, 0); }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or IndexOutOfRangeException) { /* damaged file: keep what was done */ }
        return count;
    }

    private static void Walk(byte[] d, long offset, long end, bool wide, ref int count, int depth)
    {
        if (depth > 64) return;
        int header = wide ? 24 : 12;
        while (offset + header < end)
        {
            long nodeEnd, propCount, propLength;
            if (wide)
            {
                nodeEnd = (long)BinaryPrimitives.ReadUInt64LittleEndian(d.AsSpan((int)offset));
                propCount = (long)BinaryPrimitives.ReadUInt64LittleEndian(d.AsSpan((int)offset + 8));
                propLength = (long)BinaryPrimitives.ReadUInt64LittleEndian(d.AsSpan((int)offset + 16));
            }
            else
            {
                nodeEnd = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan((int)offset));
                propCount = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan((int)offset + 4));
                propLength = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan((int)offset + 8));
            }
            if (nodeEnd == 0 || nodeEnd <= offset || nodeEnd > d.Length) return; // end-of-children marker or damage
            int nameLength = d[offset + header];
            long nameAt = offset + header + 1;
            long props = nameAt + nameLength;
            if (nameLength == UvName.Length && d.AsSpan((int)nameAt, nameLength).SequenceEqual(UvName)
                && propCount >= 1 && d[props] == (byte)'I' && BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan((int)props + 1)) > 0)
            {
                HiddenName.CopyTo(d, nameAt);
                count++;
            }
            Walk(d, props + propLength, nodeEnd, wide, ref count, depth + 1);
            offset = nodeEnd;
        }
    }
}
