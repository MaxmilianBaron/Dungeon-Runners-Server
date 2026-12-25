using System;
using System.Numerics;
using System.Runtime.InteropServices;
using DungeonRunners.Core;

namespace DungeonRunners.Utilities;

public static partial class PathMapBuilder
{
    // A native column covers 80 world units. Its right and upper edges belong
    // to the next column, including on the negative side of the origin.
    private static int FirstNodeInColumn(long column, int origin, int extent)
        => (int)Math.Clamp(CeilDiv(column * WorldCollision.NativeCollisionCellSizeXYFixed - origin,
            NodeResolutionFixed), 0L, extent);

    internal static bool RasterizeTerrain(WorldCollision.CollisionCache cache, int minX, int minY,
        bool[,] footprint, int[,] heights, bool[,] known, bool useRust)
    {
        if (cache == null || cache.HeightSurfaces.Count == 0) return false;
        int width = heights.GetLength(0), height = heights.GetLength(1);
        if (footprint.GetLength(0) != width || footprint.GetLength(1) != height ||
            known.GetLength(0) != width || known.GetLength(1) != height)
            throw new ArgumentException("Inconsistent terrain grid dimensions");
        bool accelerated = false;
        int originX = minX + NativeNodeCenterOffsetFixed;
        int originY = minY + NativeNodeCenterOffsetFixed;
        // A terrain sample replaces any earlier layout sample. Overlapping
        // terrain surfaces then compete by height, independently of order.
        var sampled = new bool[width, height];
        foreach (var box in cache.HeightSurfaces)
        {
            if (box.NativeCellKeys.Count == 0) continue;
            int x0 = FirstNodeInColumn(box.NativeMinCellX, originX, width);
            int x1 = FirstNodeInColumn((long)box.NativeMaxCellX + 1, originX, width);
            int y0 = FirstNodeInColumn(box.NativeMinCellY, originY, height);
            int y1 = FirstNodeInColumn((long)box.NativeMaxCellY + 1, originY, height);
            if (x1 <= x0 || y1 <= y0) continue;

            if (useRust && !box.EntityBounds && box.Hybrid is { HasHeightSurface: true } hybrid &&
                TerrainKernel.TrySample(box, hybrid, footprint, heights, sampled, originX, originY, x0, x1, y0, y1))
            {
                accelerated = true;
                continue;
            }
            for (int gx = x0; gx < x1; gx++)
            for (int gy = y0; gy < y1; gy++)
            {
                if (!footprint[gx, gy]) continue;
                if (!WorldCollision.Instance.TryGetSurfaceHeightFixed(box,
                    originX + gx * NodeResolutionFixed, originY + gy * NodeResolutionFixed, out int h)) continue;
                if (!sampled[gx, gy] || heights[gx, gy] < h) heights[gx, gy] = h;
                sampled[gx, gy] = true;
            }
        }
        TerrainKernel.MergeKnown(known, sampled, accelerated);
        return accelerated;
    }
}

internal static unsafe class TerrainKernel
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Patch
    {
        public int Width, Height, X0, X1, Y0, Y1, OriginX, OriginY, Step;
        public int PositionX, PositionY, PositionZ, Cos, Sin;
        public int WalkX, WalkY, Cell, Columns, Rows;
    }

    [DllImport("dr_terrain", EntryPoint = "dr_terrain_v1", ExactSpelling = true,
        CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
    private static extern int Sample(in Patch patch, short* samples, int length, bool* footprint, int* heights, bool* sampled);

    private static volatile bool unavailable;
    private static volatile bool mergeUnavailable;

    [DllImport("dr_terrain", EntryPoint = "dr_merge_known_v1", ExactSpelling = true,
        CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
    private static extern int Merge(bool* known, bool* sampled, nuint length);

    internal static bool MergeKnown(bool[,] known, bool[,] sampled, bool useRust)
    {
        if (known.GetLength(0) != sampled.GetLength(0) || known.GetLength(1) != sampled.GetLength(1))
            throw new ArgumentException("Inconsistent terrain grid dimensions");
        if (known.Length == 0 || ReferenceEquals(known, sampled)) return false;

        // Both rectangular arrays are contiguous and use one byte per boolean.
        fixed (bool* dst = known, src = sampled)
        {
            if (useRust && !mergeUnavailable)
            {
                try
                {
                    if (Merge(dst, src, (nuint)known.Length) == 1) return true;
                    mergeUnavailable = true;
                }
                catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
                {
                    mergeUnavailable = true;
                }
            }

            int i = 0;
            for (; i <= known.Length - Vector<byte>.Count; i += Vector<byte>.Count)
                (Vector.Load((byte*)dst + i) | Vector.Load((byte*)src + i)).Store((byte*)dst + i);
            for (; i < known.Length; i++) dst[i] |= src[i];
            return false;
        }
    }

    internal static bool TrySample(WorldCollision.CollisionBox box, HybridCollisionObject surface,
        bool[,] footprint, int[,] heights, bool[,] sampled, int originX, int originY, int x0, int x1, int y0, int y1)
    {
        if (unavailable) return false;
        var patch = new Patch
        {
            Width = heights.GetLength(0), Height = heights.GetLength(1),
            X0 = x0, X1 = x1, Y0 = y0, Y1 = y1,
            OriginX = originX, OriginY = originY, Step = PathMapBuilder.NodeResolutionFixed,
            PositionX = box.PositionFixedX, PositionY = box.PositionFixedY, PositionZ = box.PositionFixedZ,
            Cos = box.HeadingCosFixed, Sin = box.HeadingSinFixed,
            WalkX = surface.WalkOriginX, WalkY = surface.WalkOriginY, Cell = surface.WalkCellSize,
            Columns = surface.WalkGridX, Rows = surface.WalkGridY
        };
        var data = surface.WalkHeights;
        if (footprint.Length != heights.Length || sampled.Length != heights.Length) return false;
        try
        {
            fixed (short* values = data)
            fixed (bool* mask = footprint, seen = sampled)
            fixed (int* result = heights)
                return Sample(in patch, values, data.Length, mask, result, seen) == 1;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            unavailable = true;
            return false;
        }
    }
}
