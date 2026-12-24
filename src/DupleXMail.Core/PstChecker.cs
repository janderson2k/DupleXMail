using System.Buffers.Binary;

namespace DupleXMail.Core;

/// <summary>Reopens a finished PST and counts the messages in its node index ([MS-PST] 2.2.2.7).</summary>
public static class PstChecker
{
    public static int CountMessages(string path)
    {
        using var f = File.OpenRead(path);
        var h = new byte[564];
        f.ReadExactly(h);
        if (BinaryPrimitives.ReadUInt32LittleEndian(h) != 0x4E444221) throw new InvalidDataException("Not a PST file");
        if ((long)BinaryPrimitives.ReadUInt64LittleEndian(h.AsSpan(0xB8)) > f.Length) throw new InvalidDataException("The PST is cut short");
        return Count((long)BinaryPrimitives.ReadUInt64LittleEndian(h.AsSpan(0xE0)), 0);

        int Count(long offset, int depth)
        {
            if (depth > 8) throw new InvalidDataException("The PST index is damaged");
            var p = new byte[512];
            f.Position = offset; f.ReadExactly(p);
            int n = p[488], size = p[490], level = p[491], total = 0;
            if (p[496] != 0x81 || p[497] != 0x81 || size == 0 || n * size > 488) throw new InvalidDataException("The PST index is damaged");
            for (int i = 0; i < n; i++)
            {
                var e = p.AsSpan(i * size);
                if (level > 0) total += Count((long)BinaryPrimitives.ReadUInt64LittleEndian(e[16..]), depth + 1);
                else if ((BinaryPrimitives.ReadUInt32LittleEndian(e) & 0x1F) == 0x04) total++;   // NID_TYPE_NORMAL_MESSAGE
            }
            return total;
        }
    }
}
