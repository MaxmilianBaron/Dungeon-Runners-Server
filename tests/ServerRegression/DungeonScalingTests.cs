using DungeonRunners.Data;
using DungeonRunners.Gameplay;
using DungeonRunners.Networking;

internal static class DungeonScalingTests
{
    internal static void Run()
    {
        var ranges = new Dictionary<string, (int Low, int High)>(StringComparer.OrdinalIgnoreCase)
        {
            ["dungeon00"] = (1,5), ["dungeon01"] = (3,20), ["dungeon02"] = (10,25),
            ["dungeon03"] = (15,30), ["dungeon04"] = (20,40), ["dungeon05"] = (25,45),
            ["dungeon06"] = (30,50), ["dungeon07"] = (40,100), ["dungeon08"] = (40,90),
            ["dungeon09"] = (45,100), ["dungeon11"] = (55,100), ["dungeon15"] = (75,100),
            ["dungeon16"] = (80,100), ["elite01"] = (25,100), ["epic01"] = (1,100)
        };
        foreach (int number in new[] { 2, 3, 4, 5, 6, 8, 9, 11, 15, 16 })
        {
            string family = $"dungeon{number:D2}";
            if (!GameServer.IsPublicZone(family + "_level00")
                || !GameServer.IsPublicZone("zone." + family.ToUpperInvariant() + "_LEVEL00")
                || GameServer.IsPublicZone(family + "_level01"))
                throw new Exception($"Invalid base camp isolation for {family}");
        }
        Console.WriteLine("PASS PublicDungeonHubs");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int rooms = 0;
        foreach (string path in GCDatabase.Instance.RegisteredPaths)
        {
            if (!path.StartsWith("zone.", StringComparison.OrdinalIgnoreCase) || path[5..].Contains('.')) continue;
            string zone = path[5..];
            string family = DungeonScaling.Family(zone);
            if (!ranges.TryGetValue(family, out var bounds) || !zone.Contains('_')) continue;
            foreach (int level in new[] { 1, 8, 24, 55, 100 })
            {
                var scale = DungeonScaling.Resolve(zone, SavedCharacterLevel.ResolveRuntimeLevel(level - 1)) ?? throw new Exception(zone);
                if (scale.Level != Math.Clamp(level, bounds.Low, bounds.High)
                    || scale.MonsterLevel(0) != scale.Level
                    || scale.MonsterLevel(-200) != bounds.Low || scale.MonsterLevel(200) != bounds.High)
                    throw new Exception($"Scaling {zone} at {level}: {scale}");
            }
            seen.Add(family);
            rooms++;
        }
        if (!seen.SetEquals(ranges.Keys)) throw new Exception("Missing zones: " + string.Join(",", ranges.Keys.Except(seen)));
        var spawner = ZoneSpawner.Instance;
        const string key = "dungeon01_level01_inst91234";
        var first = DungeonScaling.Resolve("dungeon01_level01", 8).Value;
        var late = DungeonScaling.Resolve("dungeon01_level01", 19).Value;
        spawner.FreezeScaling(key, first);
        if (spawner.FreezeScaling(key, late).Level != 8) throw new Exception("Late join changed level");
        spawner.ResetZone(key);
        if (spawner.FreezeScaling(key, late).Level != 19) throw new Exception("Stale instance level");
        spawner.ResetZone(key);
        foreach (string type in new[] { "chest", "boss_chest" })
            if (new WorldEntityData { EntityType = type, AllowMultiple = true }.CanRepeatActivation)
                throw new Exception(type);
        Console.WriteLine($"PASS DungeonScaling {rooms} zones, {seen.Count} families");
    }
}
