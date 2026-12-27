using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DungeonRunners.Core;

public partial class PathMap
{
    [DllImport("dr_terrain", EntryPoint = "dr_blockers_v1", ExactSpelling = true,
        CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
    private static extern unsafe int CutEdges(ushort* grid, int width, int height, int* indices, int count, byte* output);

    private static volatile bool blockersUnavailable;

    // Pad the map by one cell so each of the eight neighbours is addressable.
    private unsafe byte[] CutBlockedEdges(HashSet<(int x, int y)> cells)
    {
        if (blockersUnavailable || NodeCount == 0 || cells.Count == 0) return null;
        int w = GridWidth + 2, h = GridHeight + 2;
        long size = (long)w * h;
        if (w < 3 || h < 3 || size > Math.Min(Array.MaxLength, 32L * NodeCount)) return null;

        // Cached maps use absolute grid indices relative to the world offset.
        // Rebase both nodes and cuts into the occupied rectangle before padding.
        var (originX, originY) = WorldToGridFixed(MinWorldFixedX, MinWorldFixedY);
        var grid = ArrayPool<ushort>.Shared.Rent((int)size);
        var indices = ArrayPool<int>.Shared.Rent(NodeCount);
        try
        {
            Array.Clear(grid, 0, (int)size);
            int i = 0;
            // Keep the node order used by WithoutCells. No world updates occur here.
            foreach (var (_, node) in _nodeGrid)
            {
                int localX = node.GridX - originX, localY = node.GridY - originY;
                if ((uint)localX >= w - 2 || (uint)localY >= h - 2) return null;
                int index = (localX + 1) * h + localY + 1;
                indices[i++] = index;
                grid[index] = node.ConnectionFlags;
            }
            foreach (var (x, y) in cells)
            {
                int localX = x - originX + 1, localY = y - originY + 1;
                if ((uint)localX < w && (uint)localY < h)
                    grid[localX * h + localY] |= 256;
            }

            var result = new byte[NodeCount];
            fixed (ushort* input = grid)
            fixed (int* nodes = indices)
            fixed (byte* output = result)
                return CutEdges(input, w, h, nodes, NodeCount, output) == 1 ? result : null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            blockersUnavailable = true;
            return null;
        }
        finally
        {
            ArrayPool<int>.Shared.Return(indices);
            ArrayPool<ushort>.Shared.Return(grid);
        }
    }

    [DllImport("dr_terrain", EntryPoint = "dr_regions_v1", ExactSpelling = true,
        CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
    private static extern unsafe int LabelRegions(int* grid, int count, int width, int* queue, int capacity);
    private static volatile bool regionsUnavailable;

    private unsafe bool TryLabelRegions()
    {
        if (regionsUnavailable || NodeCount == 0) return false;
        int w = GridWidth + 2, h = GridHeight + 2;
        long cells = (long)w * h;
        if (w < 3 || h < 3 || cells > Math.Min(Array.MaxLength, 32L * NodeCount)) return false;
        var (x, y) = WorldToGridFixed(MinWorldFixedX, MinWorldFixedY);
        var grid = ArrayPool<int>.Shared.Rent((int)cells);
        var queue = ArrayPool<int>.Shared.Rent(NodeCount);
        try
        {
            Array.Clear(grid, 0, (int)cells);
            int Index(PathNode n) => (n.GridY - y + 1) * w + n.GridX - x + 1;
            foreach (var (_, n) in _nodeGrid)
            {
                if ((uint)(n.GridX - x) >= w - 2 || (uint)(n.GridY - y) >= h - 2) return false;
                if (n.IsWalkable) grid[Index(n)] = -1 - n.ConnectionFlags;
            }
            fixed (int* g = grid, q = queue)
                if (LabelRegions(g, (int)cells, w, q, NodeCount) != 1) return false;
            foreach (var (_, n) in _nodeGrid) n.ConnectedSpaceId = grid[Index(n)] - 1;
            return true;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            regionsUnavailable = true;
            return false;
        }
        finally
        {
            ArrayPool<int>.Shared.Return(queue);
            ArrayPool<int>.Shared.Return(grid);
        }
    }
}
