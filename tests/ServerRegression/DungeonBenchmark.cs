using System.Diagnostics;
using System.Security.Cryptography;
using DungeonRunners.Core;
using DungeonRunners.Gameplay;
using DungeonRunners.Utilities;

internal static class DungeonBenchmark
{
    internal static void Run()
    {
        NavigationTests.CachedMaps(true);
        const uint seed = 0xB8C82FBB;
        foreach (var zone in new[] { "dungeon00_level01", "dungeon00_level03", "dungeon01_level01" })
        {
            DungeonMazeSpawner.ProceduralDungeonSnapshot Build() =>
                DungeonMazeSpawner.GenerateSnapshot(zone, seed, 0, zone, generatorLevel: 6);
            var reference = Build();
            var expected = Fingerprint(reference.PathMap
                ?? throw new InvalidOperationException($"Missing path map for {zone}"));
            var times = new double[5];
            var bytes = new long[times.Length];
            for (int i = 0; i < times.Length; ++i)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                var map = Build().PathMap;
                times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                bytes[i] = GC.GetAllocatedBytesForCurrentThread() - before;
                if (Fingerprint(map) != expected)
                    throw new InvalidOperationException($"Path map changed across runs for {zone}");
            }
            Array.Sort(times);
            Array.Sort(bytes);
            Console.WriteLine(FormattableString.Invariant($"{zone} median_ms={times[2]:F2} allocated_bytes={bytes[2]} sha256={expected}"));
            if (File.Exists(Path.Combine(AppContext.BaseDirectory, "dr_terrain.dll")))
                CompareTerrain(zone, reference);
        }
    }

    private static void CompareMask(string zone, bool[,] footprint, bool[,] sampled)
    {
        var output = (bool[,])footprint.Clone();
        var managed = new List<double>(64);
        var rust = new List<double>(64);
        for (int i = -32; i < 128; i++)
        {
            bool native = (i & 3) is 1 or 2;
            Array.Copy(footprint, output, output.Length);
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            bool used = TerrainKernel.MergeKnown(output, sampled, native);
            double us = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
            if (used != native || bytes != GC.GetAllocatedBytesForCurrentThread())
                throw new InvalidOperationException("Unexpected mask backend or allocation");
            for (int x = 0; x < output.GetLength(0); x++)
            for (int y = 0; y < output.GetLength(1); y++)
                if (output[x,y] != (footprint[x,y] | sampled[x,y]))
                    throw new InvalidOperationException($"Mask mismatch at {zone} ({x},{y})");
            if (i >= 0) (native ? rust : managed).Add(us);
        }
        foreach (var (name, times) in new[] { ("managed", managed), ("rust", rust) })
        {
            times.Sort();
            double median = (times[31] + times[32]) / 2;
            Console.WriteLine(FormattableString.Invariant($"mask {zone} cells={output.Length} {name} n=64 median_us={median:F2} min_us={times[0]:F2} max_us={times[^1]:F2}"));
        }
    }

    private static void CompareTerrain(string zone, DungeonMazeSpawner.ProceduralDungeonSnapshot snapshot)
    {
        var map = snapshot.PathMap;
        int width = map.GridWidth, height = map.GridHeight;
        var mask = new bool[width, height];
        for (int x = 0; x < width; ++x)
        for (int y = 0; y < height; ++y)
            mask[x, y] = map.GetNodeAt(x, y) != null;

        var heights = new int[width, height];
        var known = new bool[width, height];
        double Sample(bool native)
        {
            Array.Clear(heights);
            Array.Clear(known);
            long start = Stopwatch.GetTimestamp();
            bool used = PathMapBuilder.RasterizeTerrain(snapshot.Collision, map.MinWorldFixedX, map.MinWorldFixedY,
                mask, heights, known, native);
            double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (used != native)
                throw new InvalidOperationException($"Unexpected sampler for {zone}");
            return elapsed;
        }

        Sample(false);
        var expectedHeights = (int[,])heights.Clone();
        var expectedKnown = (bool[,])known.Clone();
        var managed = new List<double>();
        var rust = new List<double>();
        // Reverse the order every pair so both samplers see warm and cold inputs.
        for (int i = -8; i < 64; ++i)
        {
            bool native = (i & 3) is 1 or 2;
            double elapsed = Sample(native);
            for (int x = 0; x < width; ++x)
            for (int y = 0; y < height; ++y)
                if (heights[x, y] != expectedHeights[x, y] || known[x, y] != expectedKnown[x, y])
                    throw new InvalidOperationException($"Terrain changed at {zone} ({x},{y}), native={native}");
            if (i >= 0) (native ? rust : managed).Add(elapsed);
        }
        Report("managed", managed);
        Report("rust", rust);
        NavigationTests.Benchmark(zone, mask, expectedKnown, expectedHeights);
        if (System.Runtime.Intrinsics.X86.Avx2.IsSupported)
            CompareMask(zone, mask, expectedKnown);

        void Report(string backend, List<double> samples)
        {
            samples.Sort();
            int mid = samples.Count / 2;
            double median = (samples[mid - 1] + samples[mid]) / 2;
            Console.WriteLine(FormattableString.Invariant($"terrain {zone} {width}x{height} {backend} n={samples.Count} median_ms={median:F3} min_ms={samples[0]:F3} max_ms={samples[^1]:F3}"));
        }
    }

    internal static string Fingerprint(PathMap map)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write(map.GridWidth);
        writer.Write(map.GridHeight);
        int count = 0;
        // Cached grids can start at a negative index or a nonzero offset.
        foreach (var node in map.Nodes.OrderBy(n => n.GridY).ThenBy(n => n.GridX))
        {
            count++;
            writer.Write(node.GridX);
            writer.Write(node.GridY);
            writer.Write(node.WorldFixedX);
            writer.Write(node.WorldFixedY);
            writer.Write(node.HeightFixed);
            writer.Write(node.ConnectionFlags);
            writer.Write(node.SolidFlag);
            writer.Write(node.VisitedDirectionFlags);
            writer.Write(node.ConnectedSpaceId);
        }
        if (count != map.NodeCount || count == 0)
            throw new InvalidOperationException($"Path map coverage {count}/{map.NodeCount}");
        return Convert.ToHexString(SHA256.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)));
    }
}
