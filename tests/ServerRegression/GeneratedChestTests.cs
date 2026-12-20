using DungeonRunners.Core;
using DungeonRunners.Gameplay;

internal static class GeneratedChestTests
{
    internal static void OpenAdjacentChests()
    {
        const string room = "dungeon00_level02", key = room + "_inst10012";
        var snapshot = DungeonMazeSpawner.GenerateSnapshot(room, 0xB2117A37, 0, key, generatorLevel: 6);
        var original = snapshot.PathMap ?? throw new InvalidOperationException("Missing loot room");
        var west = snapshot.WorldEntities.Single(e => e.IsChest && e.PosFixedX == 152320 && e.PosFixedY == -69120);
        var east = snapshot.WorldEntities.Single(e => e.IsChest && e.PosFixedX == 162560 && e.PosFixedY == -71680);
        var maps = PathMapCatalog.Instance;
        var collision = WorldCollision.Instance;
        bool Take(WorldEntityData chest) => maps.RemoveChest(key, chest.PosFixedX, chest.PosFixedY, chest.PosFixedZ);
        bool Solid(WorldEntityData chest) => collision.IsPointBlockedFixed(room, key,
            chest.PosFixedX, chest.PosFixedY, chest.PosFixedZ + 512, 256);
        // The companion repositions across the west chest's footprint just after looting.
        static int FollowDistance(PathMap map) => map.CastGroundRayDistanceFixed(154713, -72663, -108, 232, 7424);
        maps.RegisterInstancePathMap(key, original);
        collision.RegisterProceduralInstance(snapshot.Collision);
        try
        {
            if (FollowDistance(original) != 2638 || !Solid(west) || !Solid(east))
                throw new InvalidOperationException("The unopened chests must block the room");
            if (!Take(east) || FollowDistance(maps.GetPathMap(key)) != 2638 || !Solid(west))
                throw new InvalidOperationException("Opening the east chest changed the west chest");
            if (!Take(west) || Take(west))
                throw new InvalidOperationException("The west chest must open exactly once");
            int distance = FollowDistance(maps.GetPathMap(key));
            if (distance != 7424 || Solid(west) || Solid(east) || FollowDistance(original) != 2638)
                throw new InvalidOperationException($"Looted chest still affects movement or shared terrain, distance={distance}");
        }
        finally
        {
            maps.UnregisterInstancePathMap(key);
            collision.ClearInstance(key);
        }
    }
}
