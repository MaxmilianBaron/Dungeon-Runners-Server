using System.Diagnostics;
using DungeonRunners.Core;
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
    {
        var times = new[] { new List<double>(), new List<double>() };
        var bytes = new[] { new List<long>(), new List<long>() };
        for (int i=-8; i<32; i++)
        {
            int mode = (i&3) is 1 or 2 ? 1 : 0;
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            var map = build(mode==1);
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            allocated = GC.GetAllocatedBytesForCurrentThread()-allocated;
            grid.Compare(reference,map);
            if (i<0) continue;
            times[mode].Add(ms);
            bytes[mode].Add(allocated);
        }
        for (int mode=0;mode<2;mode++)
        {
            var t=times[mode]; t.Sort(); bytes[mode].Sort();
            string backend = mode==0 ? "managed" : "rust";
            Console.WriteLine(FormattableString.Invariant($"{operation} {zone} nodes={reference.NodeCount} {backend} n=16 median_ms={(t[7]+t[8])/2:F3} min_ms={t[0]:F3} max_ms={t[^1]:F3} bytes={bytes[mode][8]}"));
        }
    }
}
