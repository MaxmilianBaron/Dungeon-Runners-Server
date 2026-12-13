using System;
using System.Buffers.Binary;

namespace DungeonRunners.Networking;

internal static class GameFrameReader
{
    // Zero retains a partial frame. A negative value rejects an invalid header.
    public static int Length(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty) return 0;
        if (bytes[0] == 0x03) return bytes.Length >= 4 ? 4 : 0;
        if (bytes[0] is not (0x0A or 0x0E or 0x10)) return 1;
        const int headerSize = 8;
        if (bytes.Length < headerSize) return 0;
        uint body = BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]);
        if (bytes[0] != 0x0A) body &= 0x00FFFFFFu;
        if (body > 1024 * 1024) return -1;
        int length = headerSize + (int)body;
        return bytes.Length >= length ? length : 0;
    }
}
