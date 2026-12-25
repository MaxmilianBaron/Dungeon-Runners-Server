using DungeonRunners.Core;
using DungeonRunners.Utilities;

internal static class TerrainTests
{
    private static HybridCollisionObject Surface()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((byte)0);
        writer.Write("HybridCollisionObject"u8);
        writer.Write((byte)0);
        writer.Write(0);
        foreach (int value in new[] { 10, -80, -80, 17, 17 }) writer.Write(value);
        for (int i = 0; i < 17 * 17; i++)
            writer.Write((short)(i == 149 ? -32767 : i == 98 ? 90 : i % 31 - 17));
        for (int i = 0; i < 7; i++) writer.Write(0);
        if (!HybridCollisionObject.TryParse("test", stream.ToArray(), out var surface, out var error))
            throw new InvalidOperationException(error);
        return surface;
    }

    public static void MaskParity()
    {
        foreach (bool native in new[] { false, true })
        foreach (int width in new[] { 1, 15, 16, 31, 32, 33, 257, 321 })
        {
            var known = new bool[width, 321];
            var sampled = new bool[width, 321];
            for (int i = 0; i < known.Length; i++)
            {
                known[i / 321, i % 321] = i % 3 == 0;
                sampled[i / 321, i % 321] = i % 7 == 0;
            }
            bool used = TerrainKernel.MergeKnown(known, sampled, native);
            if (used != (native && System.Runtime.Intrinsics.X86.Avx2.IsSupported &&
                File.Exists(Path.Combine(AppContext.BaseDirectory, "dr_terrain.dll"))))
                throw new InvalidOperationException("Unexpected mask backend");
            for (int i = 0; i < known.Length; i++)
                if (known[i / 321, i % 321] != (i % 3 == 0 || i % 7 == 0))
                    throw new InvalidOperationException($"Mask mismatch at {i}");
        }
    }

    public static void HeightParity()
    {
        const int size = 23;
        const int origin = -115 * 256;
        var shape = Surface();
        var cache = new WorldCollision.CollisionCache();
        var mask = new bool[size, size];
        for (int x = 0; x < size; x++)
        for (int y = 0; y < size; y++) mask[x,y] = (x + y) % 11 != 0;
        var world = WorldCollision.Instance;
        foreach (var (sin, cos, z) in new[] { (0, 256, 2), (-256, 0, -4), (181, 181, 0) })
        {
            var box = new WorldCollision.CollisionBox
            {
                Hybrid = shape, PositionFixedX = 47, PositionFixedY = -101, PositionFixedZ = z,
                HeadingCosFixed = cos, HeadingSinFixed = sin,
                NativeMinCellX = -1, NativeMaxCellX = 1, NativeMinCellY = -2, NativeMaxCellY = 0,
                NativeMinCellZ = z, NativeMaxCellZ = z+1,
                ObjectPath = $"object{z}", SourceOrder = cache.HeightSurfaces.Count
            };
            for (int x = -1; x <= 1; x++)
            for (int y = -2; y <= 0; y++)
            for (int k = z; k <= z+1; k++)
                box.NativeCellKeys.Add(new(x, y, k));
            cache.HeightSurfaces.Add(box);
            WorldCollision.RegisterNativeHeightSurface(cache, box);
        }
        var column = cache.HeightColumns[(0, 0)];
        if (!world.TryGetTerrainHeightFixed(cache, 0, 0, 0, out int first, out string label) ||
            !world.TryGetTerrainHeightFixed(cache, 0, 0, 1, out int second, out string again) ||
            first != second || label == null || !ReferenceEquals(label, again))
            throw new InvalidOperationException("Repeated terrain query rebuilt its source");
        if (world.TryGetTerrainHeightFixed(cache, int.MinValue, 0, -9876, out int fallback, out var missing) ||
            fallback != -9876 || missing != null)
            throw new InvalidOperationException("Missing terrain discarded the reference height");
        if (column.Count != 3 || !column.Select(b => b.NativeMinCellZ).SequenceEqual([-4, 0, 2]))
            throw new InvalidOperationException("Vertical order or duplicate surfaces");
        foreach (bool native in new[] { false, true })
        {
            var grid = new int[size, size];
            var known = new bool[size, size];
            for (int i = 0; i < size; i++) { grid[i,i] = 9000; known[i,i] = true; }
            bool used = PathMapBuilder.RasterizeTerrain(cache, origin, origin, mask, grid, known, native);
            if (used != (native && File.Exists(Path.Combine(AppContext.BaseDirectory, "dr_terrain.dll"))))
                throw new InvalidOperationException("Unexpected terrain backend");
            int hits = 0;
            for (int x = 0; x < size; x++)
            for (int y = 0; y < size; y++)
            {
                int expected = x == y ? 9000 : 0;
                bool found = mask[x,y] && world.TryGetTerrainHeightFixed(cache,
                    origin + 1280 + x * 2560, origin + 1280 + y * 2560, expected, out expected, out _);
                if (found) hits++;
                if (known[x,y] != (found || x == y) || grid[x,y] != expected)
                    throw new InvalidOperationException($"Terrain mismatch at {x},{y}, native={native}");
            }
            if (hits < 100) throw new InvalidOperationException("Sparse test terrain");
        }
    }
}
