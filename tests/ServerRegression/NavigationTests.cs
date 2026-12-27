using System.Diagnostics;
using DungeonRunners.Core;
using DungeonRunners.Database;
using DungeonRunners.Gameplay;
using DungeonRunners.Utilities;

internal static class NavigationTests
{
    private sealed class Grid(int width, int height)
    {
        internal readonly bool[,] Known = new bool[width,height];
        internal readonly bool[,] Blocked = new bool[width,height];
        internal readonly bool[,] Footprint = new bool[width,height];
        internal readonly int[,] Z = new int[width,height];

        internal PathMap Build(int sx, int sy, bool native)
        {
            const int origin = -300000, step = PathMapBuilder.NodeResolutionFixed;
            var map = PathMap.CreateEmptyFixed("test", origin, origin + width * step, origin, origin + height * step);
            if (native)
            {
                if (!PathMapBuilder.TryBuildGrid(map, sx, sy, origin, origin, Known, Blocked, Footprint, Z, out _))
                    throw new InvalidOperationException("Native navigation unavailable");
            }
            else
                PathMapBuilder.BuildNativeGraph(map, origin + sx*step, origin + sy*step, origin, origin,
                    width, height, Known, Blocked, Footprint, Z, out _, out _, false);
            return map;
        }

        internal void Compare(PathMap a, PathMap b)
        {
            if (a.NativeConnectedNodeCount != b.NativeConnectedNodeCount ||
                a.NativeSpaceIdGeneration != b.NativeSpaceIdGeneration ||
                a.WalkableCount != b.WalkableCount || a.NodeCount != b.NodeCount ||
                !a.CopyNativeSpaceParents().SequenceEqual(b.CopyNativeSpaceParents()))
                throw new InvalidOperationException("Navigation graph state differs");
            for (int x = 0; x < width; x++)
            for (int y = 0; y < height; y++)
            {
                var l = a.GetNodeAt(x,y);
                var r = b.GetNodeAt(x,y);
                if (l?.SolidFlag != r?.SolidFlag || l?.ConnectionFlags != r?.ConnectionFlags ||
                    l?.VisitedDirectionFlags != r?.VisitedDirectionFlags || l?.HeightFixed != r?.HeightFixed ||
                    l?.WorldFixedX != r?.WorldFixedX || l?.WorldFixedY != r?.WorldFixedY)
                    throw new InvalidOperationException($"Navigation mismatch at {x},{y}");
            }
        }
    }

    internal static void CachedMaps(bool benchmark)
    {
        bool native = File.Exists(Path.Combine(AppContext.BaseDirectory, "dr_terrain.dll"));
        using var db = GameDatabase.GetConnection();
        var zones = new List<string>();
        using (var reader = GameDatabase.ExecuteReader(db, "SELECT zone_name FROM cache.pathmap_zones ORDER BY id"))
            while (reader.Read()) zones.Add(reader.GetString(0));
        if (zones.Count == 0) throw new InvalidDataException("No cached path maps");
        foreach (var zone in zones)
        {
            var map = PathMap.LoadFromSQLite(db, zone);
            var cells = map.Nodes.Where(n => n.IsWalkable).Where((_, i) => i % 127 == 0)
                .Select(n => (n.GridX, n.GridY)).ToHashSet();
            var reference = map.WithoutCells(cells, false, out _);
            if (reference.NodeCount != map.NodeCount - cells.Count || cells.Count == 0)
                throw new InvalidOperationException($"Cached blocker count differs for {zone}");
            var result = map.WithoutCells(cells, true, out bool used);
            string expected = DungeonBenchmark.Fingerprint(reference);
            if (used != native || DungeonBenchmark.Fingerprint(result) != expected)
                throw new InvalidOperationException($"Cached blockers differ for {zone}, native={used}");
            reference.RebuildRegions(false);
            var expectedRegions = reference.Nodes.Select(n => n.ConnectedSpaceId).ToArray();
            if (result.RebuildRegions(true) != native ||
                !result.Nodes.Select(n => n.ConnectedSpaceId).SequenceEqual(expectedRegions))
                throw new InvalidOperationException($"Connected regions differ for {zone}");
            if (benchmark && native)
                Measure("regions", zone, reference, 32, mode =>
                {
                    if (result.RebuildRegions(mode) != mode) throw new InvalidOperationException("Unexpected region backend");
                    return result;
                }, actual =>
                {
                    if (!actual.Nodes.Select(n => n.ConnectedSpaceId).SequenceEqual(expectedRegions))
                        throw new InvalidOperationException($"Region labels changed for {zone}");
                });
            if (benchmark && native)
                Measure("cached", zone, reference, 32, mode =>
                {
                    var cut = map.WithoutCells(cells, mode, out bool accelerated);
                    if (mode != accelerated) throw new InvalidOperationException("Unexpected cached map backend");
                    return cut;
                }, actual =>
                {
                    if (DungeonBenchmark.Fingerprint(actual) != expected)
                        throw new InvalidOperationException($"Cached map changed for {zone}");
                });
        }
        Console.WriteLine($"PASS CachedMaps {zones.Count} zones");
    }

    internal static void AlgernonCornerStart()
    {
        // The first empty cell is an isolated corner. A failed northward draw there
        // changes the remaining corridor draws and the tile west of the hub.
        var layout = DungeonMazeSpawner.GenerateSnapshot("dungeon01_level01", 0x3FE91CA1, generatorLevel: 15);
        var heights = new[] { 2560, 2586, 3738, 3840, 3840, 3840, 3840 };
        for (int i = 0; i < heights.Length; i++)
        {
            var node = layout.PathMap.GetNodeAtWorldFixed((-115 + 10 * i) * 256, 875 * 256);
            if (node == null || node.HeightFixed != heights[i] || (node.ConnectionFlags & 0x44) != 0x44)
                throw new InvalidDataException($"Missing east-west passage at offset {i}");
        }
        Console.WriteLine("PASS AlgernonCornerStart");
    }

    internal static void SeparateEncounterIsland()
    {
        const int step = PathMapBuilder.NodeResolutionFixed, origin = -300000;
        var grid = new Grid(9,5);
        for (int x = 0; x < 9; x++)
        for (int y = 0; y < 5; y++)
        {
            grid.Known[x,y] = grid.Footprint[x,y] = true;
            grid.Blocked[x,y] = x == 4;
        }
        var managed = Build(false);
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "dr_terrain.dll")))
            grid.Compare(managed, Build(true));

        PathMap Build(bool native)
        {
            using var scope = new NavigationBuildScope(native);
            var map = grid.Build(1,2,native);
            int x = origin + 7 * step + step / 2, y = origin + 2 * step + step / 2;
            if (map.GetNodeAt(7,2)?.IsWalkable == true)
                throw new InvalidOperationException("The entrance flood crossed a wall");
            PathMapBuilder.AddIsland(map, x, y, step, step, grid.Known, grid.Blocked, grid.Footprint, grid.Z);
            var count = map.NodeCount;
            PathMapBuilder.AddIsland(map, x, y, step, step, grid.Known, grid.Blocked, grid.Footprint, grid.Z);
            if (map.NodeCount != count || map.GetNodeAt(4,2)?.IsWalkable == true ||
                map.GetNodeAt(7,2)?.IsWalkable != true || !map.CanPathToFixed(x, y, x-step, y) ||
                map.CanPathToFixed(x, y, x-6*step, y))
                throw new InvalidOperationException("Portal-only terrain must stay disconnected");
            return map;
        }
    }

    internal static void GraphParity()
    {
        bool native = File.Exists(Path.Combine(AppContext.BaseDirectory, "dr_terrain.dll"));
        var random = new Random(121);
        int[] heights = [0, 0, 0, 2560, 2561, -2560, int.MaxValue, int.MinValue];
        for (int i = 0; i < 400; i++)
        {
            int w = random.Next(1,24), h = random.Next(1,24);
            var grid = new Grid(w,h);
            for (int x = 0; x < w; x++)
            for (int y = 0; y < h; y++)
            {
                grid.Known[x,y] = random.Next(12) != 0;
                grid.Footprint[x,y] = random.Next(13) != 0;
                grid.Blocked[x,y] = random.Next(10) == 0;
                grid.Z[x,y] = i%2 == 0 ? 0 : heights[random.Next(heights.Length)];
            }
            int sx = random.Next(w), sy = random.Next(h);
            var reference = grid.Build(sx,sy,false);
            if (native)
            {
                grid.Compare(reference,grid.Build(sx,sy,true));
                HashSet<(int,int)> cells = [(sx,sy), (sx+1,sy-1), (sx-1,sy+1), (0,0)];
                var managed = reference.WithoutCells(cells,false,out _);
                var actual = reference.WithoutCells(cells,true,out bool used);
                if (w*h >= 100 && reference.NodeCount*32 >= (w+3)*(h+3) && !used)
                    throw new InvalidOperationException("Blocker backend not used");
                grid.Compare(managed,actual);
            }
            else if (PathMapBuilder.TryBuildGrid(reference,sx,sy,0,0,grid.Known,grid.Blocked,grid.Footprint,grid.Z,out _))
                throw new InvalidOperationException("Missing library did not fall back");
        }
    }

    internal static void Benchmark(string zone, bool[,] mask, bool[,] known, int[,] heights)
    {
        int w = mask.GetLength(0), h = mask.GetLength(1);
        var grid = new Grid(w,h);
        Array.Copy(mask,grid.Footprint,mask.Length);
        Array.Copy(known,grid.Known,mask.Length);
        Array.Copy(heights,grid.Z,mask.Length);
        int sx = 0, sy = 0, best = int.MaxValue;
        for (int x=0; x<w; x++)
        for (int y=0; y<h; y++)
        {
            int distance = Math.Abs(x-w/2)+Math.Abs(y-h/2);
            if (mask[x,y] && known[x,y] && distance < best) (sx,sy,best)=(x,y,distance);
        }
        var reference = grid.Build(sx,sy,false);
        Measure("graph", zone, grid, reference, native => grid.Build(sx,sy,native));
        var cells = new HashSet<(int x,int y)>();
        for (int i=0; i<h; i+=3) cells.Add((sx,i));
        var cut = reference.WithoutCells(cells,false,out _);
        Measure("blockers", zone, grid, cut, native =>
        {
            var result = reference.WithoutCells(cells,native,out bool accelerated);
            if (native != accelerated) throw new InvalidOperationException("Unexpected collision backend");
            return result;
        });
    }

    private static void Measure(string operation, string zone, Grid grid, PathMap reference, Func<bool,PathMap> build)
        => Measure(operation, zone, reference, 16, build, actual => grid.Compare(reference, actual));

    private static void Measure(string operation, string zone, PathMap reference, int samples,
        Func<bool, PathMap> build, Action<PathMap> verify)
    {
        var times = new[] { new List<double>(), new List<double>() };
        var bytes = new[] { new List<long>(), new List<long>() };
        for (int i = -samples / 2; i < samples * 2; i++)
        {
            int mode = (i&3) is 1 or 2 ? 1 : 0;
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            var map = build(mode==1);
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            allocated = GC.GetAllocatedBytesForCurrentThread()-allocated;
            verify(map);
            if (i<0) continue;
            times[mode].Add(ms);
            bytes[mode].Add(allocated);
        }
        for (int mode=0;mode<2;mode++)
        {
            var t=times[mode]; t.Sort(); bytes[mode].Sort();
            string backend = mode==0 ? "managed" : "rust";
            Console.WriteLine(FormattableString.Invariant($"{operation} {zone} nodes={reference.NodeCount} {backend} n={samples} median_ms={(t[samples / 2 - 1] + t[samples / 2]) / 2:F3} p95_ms={t[(int)Math.Ceiling(samples * .95)-1]:F3} p99_ms={t[(int)Math.Ceiling(samples * .99)-1]:F3} min_ms={t[0]:F3} max_ms={t[^1]:F3} bytes={bytes[mode][samples / 2]}"));
        }
    }
}
