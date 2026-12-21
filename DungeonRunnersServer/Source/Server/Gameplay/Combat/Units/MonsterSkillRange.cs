using System;

namespace DungeonRunners.Combat;

internal readonly struct MonsterSkillRange(int maximum, int minimum)
{
    private readonly long _outer = Square(Math.Max(0, maximum));
    private readonly long _inner = Square(Math.Max(0, minimum));

    // The minimum excludes a horizontal disk. The outer bound includes elevation.
    public bool Contains(long dx, long dy, long dz, out long distanceSquared)
    {
        long horizontal = Square(dx) + Square(dy);
        distanceSquared = horizontal + Square(dz);
        return horizontal >= _inner && distanceSquared <= _outer;
    }

    private static long Square(long value) => (value * value) >> 8;
}
