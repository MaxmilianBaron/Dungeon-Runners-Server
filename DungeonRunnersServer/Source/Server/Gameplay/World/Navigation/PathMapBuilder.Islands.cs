using System;
using System.Collections.Generic;
using DungeonRunners.Core;
using DungeonRunners.Gameplay;

namespace DungeonRunners.Utilities;

public static partial class PathMapBuilder
{
    // A portal can land on a walkable island outside the entrance flood.
    // Seed only authored encounter regions with no existing walkable node.
    private static void AddEncounterIslands(PathMap map, IReadOnlyList<MazeGenerator.MazeCell> cells,
        bool[,] known, bool[,] blocked, bool[,] footprint, int[,] heights)
    {
        foreach (var cell in cells)
        {
            if (cell.IsPadding) continue;
            var entities = AuthoredWorldLayout.FindTile(cell.TileType)?.GetChild("Entities");
            if (entities == null) continue;
            foreach (var entity in entities.EnumerateChildrenInOrder())
            {
                if (!AuthoredWorldLayout.IsKindOf(entity, "EncounterObject")) continue;
                var marker = AuthoredWorldLayout.Effective(entity);
                if (!AuthoredWorldLayout.TryPosition(marker, out int x, out int y, out _)) continue;
                x += cell.WorldOriginFixedX;
                y += cell.WorldOriginFixedY;
                int halfX = marker.GetFixed32("SizeX", 50 * 256) / 2;
                int halfY = marker.GetFixed32("SizeY", 50 * 256) / 2;
                AddIsland(map, x, y, halfX, halfY, known, blocked, footprint, heights);
            }
        }
    }

    internal static void AddIsland(PathMap map, int x, int y, int halfX, int halfY,
        bool[,] known, bool[,] blocked, bool[,] footprint, int[,] heights)
    {
        int w = known.GetLength(0), h = known.GetLength(1);
        var min = map.WorldToGridFixed(x - halfX, y - halfY);
        var max = map.WorldToGridFixed(x + halfX, y + halfY);
        int sx = -1, sy = -1;
        long best = long.MaxValue;
        for (int gy = Math.Max(0, min.gridY); gy <= Math.Min(h - 1, max.gridY); gy++)
        for (int gx = Math.Max(0, min.gridX); gx <= Math.Min(w - 1, max.gridX); gx++)
        {
            if (map.GetNodeAt(gx, gy)?.IsWalkable == true) return;
            if (!known[gx, gy] || blocked[gx, gy] || !footprint[gx, gy]) continue;
            long dx = (long)map.MinWorldFixedX + gx * NodeResolutionFixed + NativeNodeCenterOffsetFixed - x;
            long dy = (long)map.MinWorldFixedY + gy * NodeResolutionFixed + NativeNodeCenterOffsetFixed - y;
            long distance = dx * dx + dy * dy;
            if (distance >= best) continue;
            best = distance;
            sx = gx;
            sy = gy;
        }
        if (sx < 0) return;
        var island = PathMap.CreateEmptyFixed(map.ZoneName,
            map.MinWorldFixedX, map.MaxWorldFixedX, map.MinWorldFixedY, map.MaxWorldFixedY);
        BuildNativeGraph(island, map.MinWorldFixedX + sx * NodeResolutionFixed,
            map.MinWorldFixedY + sy * NodeResolutionFixed, map.MinWorldFixedX, map.MinWorldFixedY,
            w, h, known, blocked, footprint, heights, out _, out _, NavigationBuildScope.AllowNative);
        map.AppendIsland(island);
    }
}
