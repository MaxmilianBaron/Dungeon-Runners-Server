using System;
using DungeonRunners.Core;
using System.Buffers;
using System.Runtime.InteropServices;

namespace DungeonRunners.Utilities;

public static partial class PathMapBuilder
{
    [StructLayout(LayoutKind.Sequential)]
    private struct GridCell
    {
        public byte Solid, Edges, Visited;
    }

    [DllImport("dr_terrain", EntryPoint = "dr_navigation_v1", ExactSpelling = true,
        CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
    private static extern unsafe int Traverse(int width, int height, int seed, uint step,
        bool* known, bool* blocked, bool* footprint, int* z, GridCell* cells, int* queue);

    private static volatile bool navigationUnavailable;

    internal static unsafe bool TryBuildGrid(PathMap map, int sx, int sy, int minX, int minY,
        bool[,] known, bool[,] blocked, bool[,] footprint, int[,] heights, out int connected)
    {
        connected = 0;
        int w = heights.GetLength(0), h = heights.GetLength(1);
        if (navigationUnavailable || (uint)sx >= w || (uint)sy >= h) return false;
        if (known.GetLength(0) != w || known.GetLength(1) != h ||
            blocked.GetLength(0) != w || blocked.GetLength(1) != h ||
            footprint.GetLength(0) != w || footprint.GetLength(1) != h)
            throw new ArgumentException("Inconsistent navigation grid dimensions");

        var cells = new GridCell[heights.Length];
        int[] queue = ArrayPool<int>.Shared.Rent(cells.Length);
        try
        {
            fixed (int* q = queue, z = heights)
            fixed (bool* k = known, b = blocked, f = footprint)
            fixed (GridCell* c = cells)
                connected = Traverse(w, h, sx * h + sy, HeightConnectThresholdFixed, k, b, f, z, c, q);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            navigationUnavailable = true;
            return false;
        }
        finally
        {
            ArrayPool<int>.Shared.Return(queue);
        }
        if (connected < 0) return false;

        // Preserve the insertion order consumed by path selection and snapshots.
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            var c = cells[x * h + y];
            if (c.Solid == 0) continue;
            var node = new PathNode { GridX = x, GridY = y, SolidFlag = c.Solid,
                ConnectionFlags = c.Edges, VisitedDirectionFlags = c.Visited };
            map.SetNodeFixed(node, minX + x * NodeResolutionFixed + NativeNodeCenterOffsetFixed,
                minY + y * NodeResolutionFixed + NativeNodeCenterOffsetFixed, known[x,y] ? heights[x,y] : 0);
        }
        var parents = new byte[0xFD];
        if (connected > 0) parents[1] = 1;
        map.SetNativeGraphState(parents[1], parents, connected);
        return true;
    }
}
