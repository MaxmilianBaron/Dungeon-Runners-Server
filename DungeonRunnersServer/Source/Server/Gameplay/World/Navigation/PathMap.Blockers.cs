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

        var grid = ArrayPool<ushort>.Shared.Rent((int)size);
        var indices = ArrayPool<int>.Shared.Rent(NodeCount);
        try
        {
            Array.Clear(grid, 0, (int)size);
            int i = 0;
            // Keep the node order used by WithoutCells. No world updates occur here.
            foreach (var (_, node) in _nodeGrid)
            {
                if ((uint)node.GridX >= w - 2 || (uint)node.GridY >= h - 2) return null;
                int index = (node.GridX + 1) * h + node.GridY + 1;
                indices[i++] = index;
                grid[index] = node.ConnectionFlags;
            }
            foreach (var (x, y) in cells)
                if ((uint)(x + 1) < w && (uint)(y + 1) < h)
                    grid[(x + 1) * h + y + 1] |= 256;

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
}
