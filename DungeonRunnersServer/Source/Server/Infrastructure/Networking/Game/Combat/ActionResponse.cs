using System;
using System.Buffers.Binary;

namespace DungeonRunners.Networking;

internal static class ActionResponse
{
    private static bool Header(ReadOnlySpan<byte> data, ushort component, byte kind) =>
        data.Length >= 5 && data[0] == 0x35 && BinaryPrimitives.ReadUInt16LittleEndian(data[1..]) == component
        && data[3] == kind;

    private static bool Use(ReadOnlySpan<byte> data, ushort component, byte response, byte action, byte first, byte second) =>
        data.Length >= 8 && Header(data, component, 0x01) && data[4] == response
        && data[5] == action && data[6] == first && data[7] == second;

    internal static bool MatchesCancel(ReadOnlySpan<byte> data, ushort component, byte session) =>
        Header(data, component, 0x03) && data[4] == session;

    internal static bool MatchesActivation(ReadOnlySpan<byte> data, ushort component, ushort target) =>
        data.Length >= 9 && Header(data, component, 0x01) && data[5] == 0x06
        && BinaryPrimitives.ReadUInt16LittleEndian(data[7..]) == target;

    internal static bool MatchesTarget(ReadOnlySpan<byte> data, ushort component, byte response,
        byte manipulator, byte flags, ushort target) =>
        data.Length >= 10 && Use(data, component, response, 0x50, manipulator, flags)
        && BinaryPrimitives.ReadUInt16LittleEndian(data[8..]) == target;

    internal static bool MatchesSelfCast(ReadOnlySpan<byte> data, ushort component, byte response, byte session, byte slot) =>
        Use(data, component, response, 0x52, session, slot);

    internal static bool MatchesPosition(ReadOnlySpan<byte> data, ushort component, byte response,
        byte session, byte slot, int x, int y, int z) =>
        data.Length >= 20 && Use(data, component, response, 0x51, session, slot)
        && BinaryPrimitives.ReadInt32LittleEndian(data[8..]) == x
        && BinaryPrimitives.ReadInt32LittleEndian(data[12..]) == y
        && BinaryPrimitives.ReadInt32LittleEndian(data[16..]) == z;
}
