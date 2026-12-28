using System;
using System.Collections.Generic;
using System.Linq;
using DungeonRunners.Core;
using DungeonRunners.Data;
using DungeonRunners.Gameplay;

namespace DungeonRunners.Utilities
{
    public static partial class PathMapBuilder
    {
        public static PathMap BuildAuthoredStaticWorld(string zoneName)
        {
            var world = AuthoredWorldLayout.FindWorld(zoneName);
            if (world == null || world.Generated) return null;
            GCNode waypoint = world.Entities.LastOrDefault(node => AuthoredWorldLayout.IsKindOf(node, "Waypoint"));
            if (waypoint == null || !AuthoredWorldLayout.TryPosition(waypoint, out int x, out int y, out int z))
                return null;
            var cells = new[] { new MazeGenerator.MazeCell { TileType = world.Root.CanonicalPath } };
            WorldCollision.Instance.PrepareProceduralInstance(zoneName, zoneName, cells);
            return ApplyBossRoomBlockers(Build(zoneName, cells, x, y, z, true));
        }

        internal static PathMap ApplyBossRoomBlockers(PathMap terrain)
        {
            if (terrain == null) return null;
            var world = AuthoredWorldLayout.FindWorld(terrain.ZoneName);
            if (world == null || world.Generated || !world.Entities.Any(AuthoredWorldLayout.IsBossGate)) return terrain;

            var layout = new RoomBlockers(terrain);
            foreach (GCNode entity in world.Entities)
            {
                if (!AuthoredWorldLayout.TryPosition(entity, out int x, out int y, out int z)
                    || !AuthoredEntityCollision.TryResolve(entity, out var bounds))
                    continue;

                var cells = AuthoredWorldLayout.IsBossGate(entity) ? layout.Gate
                    : AuthoredWorldLayout.IsBossChest(entity) ? layout.Chest(x, y, z)
                    : layout.Permanent;
                int heading = entity.GetFixed32("Heading", 0);
                CollectBlockedCells(terrain, cells, bounds, x, y, z, heading);
            }

            return layout.Build(false, new HashSet<(int, int, int)>());
        }

        // The layout selects these objects after terrain generation. Keep the
        // cached geometry immutable and preserve the boss gate's paired maps.
        internal static PathMap ApplyPlacementBlockers(PathMap terrain, IEnumerable<WorldEntityData> entities)
        {
            if (terrain == null || terrain.Blockers != null) return terrain;
            RoomBlockers layout = null;
            foreach (var entity in entities)
            {
                if ((!entity.IsChest && !entity.IsShrine) || string.IsNullOrEmpty(entity.GCType)
                    || !AuthoredEntityCollision.TryResolve(GCDatabase.Instance.GetNode(entity.GCType), out var bounds))
                    continue;

                layout ??= new RoomBlockers(terrain);
                var cells = entity.IsChest ? layout.Chest(entity.PosFixedX, entity.PosFixedY, entity.PosFixedZ) : layout.Permanent;
                CollectBlockedCells(terrain, cells, bounds, entity.PosFixedX, entity.PosFixedY, entity.PosFixedZ, entity.HeadingFixed);
            }
            return layout?.Build(false, new HashSet<(int, int, int)>()) ?? terrain;
        }

        private static void CollectBlockedCells(PathMap terrain, HashSet<(int x, int y)> cells,
            AuthoredEntityCollision bounds, int x, int y, int z, int heading)
        {
            // PathMap::Invalidate converts both corners to grid coordinates.
            // A lower edge on a cell boundary never invalidates the preceding cell.
            int angle = NativeZRotateTableIndex(heading);
            int cos = Combat.UnitMover.ZRotateCosFixed(angle), sin = Combat.UnitMover.ZRotateSinFixed(angle);
            int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
            foreach (var corner in new[] { (bounds.MinX, bounds.MinY), (bounds.MinX, bounds.MaxY),
                (bounds.MaxX, bounds.MinY), (bounds.MaxX, bounds.MaxY) })
            {
                RotateFixed(corner.Item1, corner.Item2, cos, sin, out int rx, out int ry);
                minX = Math.Min(minX, rx); minY = Math.Min(minY, ry);
                maxX = Math.Max(maxX, rx); maxY = Math.Max(maxY, ry);
            }
            var (left, bottom) = terrain.WorldToGridFixed(x + minX, y + minY);
            var (right, top) = terrain.WorldToGridFixed(x + maxX, y + maxY);
            for (int gx = left; gx <= right; gx++)
            for (int gy = bottom; gy <= top; gy++)
            {
                var node = terrain.GetNodeAt(gx, gy);
                if (node == null || !node.IsWalkable || node.HeightFixed - z > bounds.MaxZ
                    || node.HeightFixed - z + NativeCollisionHeightFixed < bounds.MinZ) continue;
                int dx = node.WorldFixedX - x, dy = node.WorldFixedY - y;
                AuthoredEntityCollision.ToLocalFixed(dx - NativeCollisionHalfExtentFixed,
                    dy - NativeCollisionHalfExtentFixed, heading, out int x0, out int y0);
                AuthoredEntityCollision.ToLocalFixed(dx + NativeCollisionHalfExtentFixed,
                    dy + NativeCollisionHalfExtentFixed, heading, out int x1, out int y1);
                if (Math.Min(x0, x1) <= bounds.MaxX && Math.Max(x0, x1) >= bounds.MinX
                    && Math.Min(y0, y1) <= bounds.MaxY && Math.Max(y0, y1) >= bounds.MinY)
                    cells.Add((gx, gy));
            }
        }

        private static bool TryComputeAuthoredWorldBoundsFixed(
            IEnumerable<(MazeGenerator.MazeCell Cell, TileLayout Layout)> layouts,
            out int minX, out int maxX, out int minY, out int maxY)
        {
            minX = minY = int.MaxValue;
            maxX = maxY = int.MinValue;
            foreach (var (cell, layout) in layouts)
            foreach (TilePlacement placement in layout.Placements)
            {
                GCNode objectType = GCDatabase.Instance.ResolveWithInheritance(placement.ExtendsPath);
                if (!NativeAuthoredClasses.IsDerivedFrom(objectType?.NativeClassName, "WorldObject"))
                    continue;
                GCNode description = objectType.GetChild("Description");
                if (description == null || !description.HasProperty("MinX") || !description.HasProperty("MinY")
                    || !description.HasProperty("MaxX") || !description.HasProperty("MaxY")) continue;
                int heading = NativeZRotateTableIndex(placement.HeadingFixed);
                int cos = DungeonRunners.Combat.UnitMover.ZRotateCosFixed(heading);
                int sin = DungeonRunners.Combat.UnitMover.ZRotateSinFixed(heading);
                int lowX = description.GetFixed32("MinX", 0), highX = description.GetFixed32("MaxX", 0);
                int lowY = description.GetFixed32("MinY", 0), highY = description.GetFixed32("MaxY", 0);
                foreach (var corner in new[] { (lowX, lowY), (lowX, highY), (highX, lowY), (highX, highY) })
                {
                    RotateFixed(corner.Item1, corner.Item2, cos, sin, out int rotatedX, out int rotatedY);
                    int x = checked(cell.WorldOriginFixedX + placement.XFixed + rotatedX);
                    int y = checked(cell.WorldOriginFixedY + placement.YFixed + rotatedY);
                    minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
                    minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                }
            }
            if (minX == int.MaxValue)
                return false;
            minX = NativeSceneMinFixed(minX); minY = NativeSceneMinFixed(minY);
            maxX = NativeSceneMaxFixed(maxX); maxY = NativeSceneMaxFixed(maxY);
            return true;
        }

        internal static int NativeSceneMinFixed(int value)
            => checked((((checked(value + 256) >> 8) / 640) - (value < 1 ? 1 : 0)) * 640 * 256);

        internal static int NativeSceneMaxFixed(int value)
            => checked((((checked(value - 256) >> 8) / 640) + (value < 1 ? 0 : 1)) * 640 * 256);
    }
}
