using System;

namespace DungeonRunners.Combat;

internal static class ProjectileSpread
{
    internal static int Direction(int heading, int arc, int count, int index)
    {
        if (count < 1 || count > 16 || (uint)index >= (uint)count) throw new ArgumentOutOfRangeException(nameof(index));
        // SpellBurstEffect truncates the step once in whole degrees before emitting rays.
        int degrees = Math.Clamp(arc >> 8, 0, 360);
        int step = count > 1 ? degrees / (count - 1) : 0;
        int spread = count > 1 ? step * index - degrees / 2 : 0;
        return (((heading >> 8) + spread) % 360 + 360) % 360 << 8;
    }
}
