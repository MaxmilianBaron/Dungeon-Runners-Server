using System.Security.Cryptography;
using DungeonRunners.Core;
using Snapshot = DungeonRunners.Gameplay.DungeonMazeSpawner.ProceduralDungeonSnapshot;

internal static class WorldFingerprint
{
    internal static string Compute(Snapshot layout)
    {
        using var buffer = new MemoryStream();
        using var output = new BinaryWriter(buffer);
        WriteGraph(layout.PathMap);
        output.Write(layout.PathMap.WithBossGateOpen != null);
        if (layout.PathMap.WithBossGateOpen != null) WriteGraph(layout.PathMap.WithBossGateOpen);
        output.Write(layout.LayoutRandomCalls);
        output.Write(layout.AnchorsResolved);
        Position(layout.PlayerSpawnFixedX, layout.PlayerSpawnFixedY, layout.PlayerSpawnFixedZ, layout.PlayerHeadingFixed);
        Position(layout.ExitPlayerSpawnFixedX, layout.ExitPlayerSpawnFixedY, layout.ExitPlayerSpawnFixedZ, layout.ExitPlayerHeadingFixed);
        output.Write(layout.WorldCells.Count);
        foreach (var tile in layout.WorldCells)
        {
            output.Write(tile.TileType ?? "");
            output.Write(tile.IsPadding);
            output.Write(tile.Connections ?? "");
            output.Write(tile.WorldOriginFixedX);
            output.Write(tile.WorldOriginFixedY);
        }
        output.Write(layout.Spawns.Count);
        foreach (var unit in layout.Spawns)
        {
            output.Write(unit.gcType ?? "");
            output.Write(unit.spawnGcTypeOverride ?? "");
            output.Write(unit.encounterChoiceIndex);
            Position(unit.PosFixedX, unit.PosFixedY, unit.PosFixedZ, unit.HeadingFixed);
        }
        output.Write(layout.WorldEntities.Count);
        foreach (var entity in layout.WorldEntities)
        {
            output.Write(entity.GCType ?? "");
            output.Write(entity.EntityType ?? "");
            Position(entity.PosFixedX, entity.PosFixedY, entity.PosFixedZ, entity.HeadingFixed);
        }
        output.Write(layout.Npcs.Count);
        foreach (var npc in layout.Npcs)
        {
            output.Write(npc.gcType ?? "");
            Position(npc.PosFixedX, npc.PosFixedY, npc.PosFixedZ, npc.HeadingFixed);
        }
        output.Write(layout.Waypoints.Count);
        foreach (var point in layout.Waypoints)
        {
            output.Write(point.name ?? "");
            Position(point.PosFixedX, point.PosFixedY, point.PosFixedZ, point.HeadingFixed);
        }
        output.Write(layout.Checkpoints.Count);
        foreach (var point in layout.Checkpoints)
        {
            output.Write(point.gcType ?? "");
            Position(point.PosFixedX, point.PosFixedY, point.PosFixedZ, point.HeadingFixed);
        }
        output.Write(layout.Portals.Count);
        foreach (var portal in layout.Portals)
        {
            output.Write(portal.targetZone ?? "");
            output.Write(portal.spawnPoint ?? "");
            Position(portal.PosFixedX, portal.PosFixedY, portal.PosFixedZ, portal.HeadingFixed);
        }
        return Convert.ToHexString(SHA256.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)));

        void WriteGraph(PathMap map)
        {
            if (map == null || map.WalkableCount == 0)
                throw new InvalidDataException("Empty path map");
            output.Write(map.WorldOffsetFixedX);
            output.Write(map.WorldOffsetFixedY);
            output.Write(map.MinWorldFixedX);
            output.Write(map.MinWorldFixedY);
            output.Write(map.MaxWorldFixedX);
            output.Write(map.MaxWorldFixedY);
            output.Write(map.WalkableCount);
            output.Write(map.HasNativeGraphState);
            output.Write(map.NativeConnectedNodeCount);
            output.Write(map.NativeSpaceIdGeneration);
            output.Write(map.CopyNativeSpaceParents());
            output.Write(DungeonBenchmark.Fingerprint(map));
        }

        void Position(int x, int y, int z, int heading)
        {
            output.Write(x);
            output.Write(y);
            output.Write(z);
            output.Write(heading);
        }
    }
}
