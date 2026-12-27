using System.Diagnostics;
using DungeonRunners.Core;
using DungeonRunners.Data;
using DungeonRunners.Database;
using DungeonRunners.Gameplay;
using DungeonRunners.Utilities;
using Mono.Data.Sqlite;
using Snapshot = DungeonRunners.Gameplay.DungeonMazeSpawner.ProceduralDungeonSnapshot;

internal static class WorldMapAudit
{
    private static readonly uint[] DefaultSeeds = [0xB8C82FBB, 0x13AC363D, 0xAD12551A, 0x3FE91CA1];
    private enum Source { Generated, Static, Cache }

    private readonly record struct Sample(Snapshot Snapshot, NavigationKernels Used, double Milliseconds, long Bytes);

    internal static void Run()
    {
        var seeds = Environment.GetEnvironmentVariable("DR_WORLD_SEEDS") is { Length: > 0 } ids
            ? ids.Split(',').Select(s => Convert.ToUInt32(s, 16)).Distinct().ToArray() : DefaultSeeds;
        string filter = Environment.GetEnvironmentVariable("DR_WORLD_ZONE");
        bool boundaries = Environment.GetEnvironmentVariable("DR_WORLD_BOUNDARIES") == "1";
        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "dr_terrain.dll")))
            throw new InvalidOperationException("The world comparison requires a native terrain build.");
        using var db = GameDatabase.GetConnection();
        var zones = GCDatabase.Instance.RegisteredPaths
            .Where(p => p.StartsWith("zone.", StringComparison.OrdinalIgnoreCase) && !p[5..].Contains('.'))
            .Select(p => p[5..].ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        var cached = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using (var reader = GameDatabase.ExecuteReader(db, "SELECT zone_name FROM cache.pathmap_zones"))
            while (reader.Read()) cached.Add(reader.GetString(0), reader.GetString(0));
        if (zones.Count == 0 || !zones.IsSupersetOf(cached.Keys.Select(k => k.ToLowerInvariant())))
            throw new InvalidDataException("Zone catalog and path map cache disagree");

        int compared = 0, failures = 0;
        var used = NavigationKernels.None;
        if (!string.IsNullOrEmpty(filter) && !zones.Contains(filter))
            throw new InvalidDataException($"Unknown zone {filter}");
        foreach (var zone in zones.Order(StringComparer.Ordinal))
        {
            if (!string.IsNullOrEmpty(filter) && zone != filter) continue;
            bool generated = DungeonMazeSpawner.IsProceduralZone(zone);
            bool cache = cached.TryGetValue(zone, out var key);
            byte level = DungeonScaling.Resolve(zone, 15)?.Level ?? 15;
            var kind = generated ? Source.Generated : cache ? Source.Cache : Source.Static;
            // Procedural maps may also have an independent, precomputed grid.
            if (generated && cache) Compare(Source.Cache, 0);
            for (int i = 0; i < seeds.Length; i++) Compare(kind, i);
            if (boundaries)
            {
                var visited = new HashSet<byte> { level };
                foreach (byte input in new byte[] { 1, 100 })
                {
                    level = DungeonScaling.Resolve(zone, input)?.Level ?? input;
                    if (visited.Add(level)) Compare(kind, 0);
                }
            }

            void Compare(Source source, int index)
            {
                uint seed = seeds[index];
                string id = $"{zone} source={source} seed={seed:X8} level={level}";
                try
                {
                    if (AuthoredWorldLayout.FindWorld(zone) == null)
                        throw new InvalidDataException("Missing world definition");
                    Sample Build(bool native) => Measure(db, zone, key, source, level, seed, native);
                    if (index == 0)
                    {
                        Build(false);
                        Build(true);
                    }
                    bool nativeFirst = (compared & 1) != 0;
                    var first = Build(nativeFirst);
                    var second = Build(!nativeFirst);
                    var (managed, rust) = nativeFirst ? (second, first) : (first, second);
                    if (managed.Used != NavigationKernels.None)
                        throw new InvalidOperationException("Native calls in managed baseline");
                    if (source != Source.Cache && !rust.Used.HasFlag(NavigationKernels.Graph))
                        throw new InvalidOperationException("Native graph not executed");
                    string expected = WorldFingerprint.Compute(managed.Snapshot);
                    if (WorldFingerprint.Compute(rust.Snapshot) != expected)
                        throw new InvalidOperationException("Navigation or placement fingerprint differs");
                    var layout = managed.Snapshot;
                    used |= rust.Used;
                    compared++;
                    Console.WriteLine(FormattableString.Invariant(
                        $"WORLD {id} nodes={layout.PathMap.NodeCount} draws={layout.LayoutRandomCalls} spawns={layout.Spawns.Count} kernels={(int)rust.Used} managed_ms={managed.Milliseconds:F3} rust_ms={rust.Milliseconds:F3} managed_bytes={managed.Bytes} rust_bytes={rust.Bytes} sha256={expected}"));
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    failures++;
                    Console.WriteLine($"FAIL {id} {ex.GetType().Name} {ex.Message}");
                }
            }
        }
        Console.WriteLine($"Worlds zones={(string.IsNullOrEmpty(filter) ? zones.Count : 1)} cache={cached.Count} seeds={seeds.Length} compared={compared} failed={failures} kernels={used}");
        if (failures != 0 || compared == 0 || (string.IsNullOrEmpty(filter) && used != (NavigationKernels.Heights | NavigationKernels.Graph | NavigationKernels.Blockers)))
            throw new InvalidOperationException("Incomplete world comparison");
    }

    private static Sample Measure(SqliteConnection db, string zone, string key, Source source, byte level, uint seed, bool native)
    {
        using var scope = new NavigationBuildScope(native);
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        Snapshot result;
        if (source == Source.Generated)
            result = DungeonMazeSpawner.GenerateSnapshot(zone, seed, generatorLevel: level);
        else
        {
            var map = source == Source.Cache
                ? PathMapBuilder.ApplyBossRoomBlockers(PathMap.LoadFromSQLite(db, key))
                : PathMapBuilder.BuildAuthoredStaticWorld(zone);
            result = DungeonMazeSpawner.PopulateStaticSnapshot(zone, seed, level, map);
        }
        var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        return new Sample(result, scope.Used, ms, GC.GetAllocatedBytesForCurrentThread() - bytes);
    }
}
