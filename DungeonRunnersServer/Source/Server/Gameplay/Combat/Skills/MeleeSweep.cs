using System;
using DungeonRunners.Core;
using DungeonRunners.Utilities;

namespace DungeonRunners.Combat;

// MeleeWeapon::doHit(ArcHitContext) tests a point one reach along each candidate bearing.
internal readonly record struct MeleeSweep(int X, int Y, int Facing, int Reach, int Arc)
{
    internal int ScanRadius => (int)Math.Min(int.MaxValue, 2L * Reach);

    internal bool TryContact(int targetX, int targetY, out int x, out int y)
    {
        x = X;
        y = Y;
        int bearing = UnitMover.GetDestHeadingFixed(targetX - X, targetY - Y);
        int delta = Math.Abs((bearing - Facing) % (360 << 8));
        if (Math.Min(delta, (360 << 8) - delta) >= Arc / 2) return false;

        var direction = VectorType2D.FromHeading(new Fixed32(bearing));
        x += (int)(((long)direction.X.RawValue * Reach) >> 8);
        y += (int)(((long)direction.Y.RawValue * Reach) >> 8);
        long dx = targetX - (long)x;
        long dy = targetY - (long)y;
        return ((dx * dx) >> 8) + ((dy * dy) >> 8) <= ((long)Reach * Reach >> 8);
    }

    internal bool CanHit(PathMap map, int targetX, int targetY)
        => TryContact(targetX, targetY, out int x, out int y)
            && (map == null || map.GetReachabilityFixed(X, Y, x, y) == PathReachability.Reachable);
}
