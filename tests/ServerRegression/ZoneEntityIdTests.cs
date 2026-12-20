using System.Reflection;
using DungeonRunners.Core;
using DungeonRunners.Gameplay;
using DungeonRunners.Networking;

internal static class ZoneEntityIdTests
{
    private static Action<RRConnection> Bind(GameServer server, string method) =>
        typeof(GameServer).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Action<RRConnection>>(server);

    public static void RepeatedTransfers()
    {
        var server = new GameServer();
        var spawn = Bind(server, "EnsureReplicaEntityIds");
        var leave = Bind(server, "ClearConnZoneEntities");
        var staying = new RRConnection(1, null, null);
        var moving = new RRConnection(2, null, null);
        spawn(staying);
        ushort[] previous = [];
        // Five replica IDs per visit. Cross the entire 24,406-ID wire range twice.
        for (int visit = 0; visit < 10_000; ++visit)
        {
            spawn(moving);
            ushort[] current = [moving.ReplicaAvatarId, moving.ReplicaBehaviorId,
                moving.ReplicaManipId, moving.ReplicaModId, moving.ReplicaPlayerId];
            if (current.Distinct().Count() != current.Length || current.Any(previous.Contains)
                || current.Contains(staying.ReplicaAvatarId) || !current.All(NetworkEntityIdRegistry.IsReserved))
                throw new InvalidOperationException("Replica ID was still visible to a client");
            moving.ReplicaAvatarId = moving.ReplicaBehaviorId = moving.ReplicaManipId =
                moving.ReplicaModId = moving.ReplicaPlayerId = 0;
            leave(moving);
            if (previous.Any(NetworkEntityIdRegistry.IsReserved) || !current.All(NetworkEntityIdRegistry.IsReserved))
                throw new InvalidOperationException("Transfer did not retire the previous zone's reservations");
            previous = current;
        }
        if (!NetworkEntityIdRegistry.IsReserved(staying.ReplicaAvatarId))
            throw new InvalidOperationException("Another player's ID was released");
        var close = Bind(server, "CloseConnectionEntityIds");
        spawn(moving);
        close(moving);
        close(moving);
        if (previous.Any(NetworkEntityIdRegistry.IsReserved) || NetworkEntityIdRegistry.IsReserved(moving.ReplicaAvatarId)
            || !NetworkEntityIdRegistry.IsReserved(staying.ReplicaAvatarId))
            throw new InvalidOperationException("Disconnect did not release exactly the departing player's IDs");
        close(staying);
    }

    public static void SharedNpcLifetime()
    {
        var server = new GameServer();
        var snapshot = new DungeonMazeSpawner.ProceduralDungeonSnapshot();
        snapshot.Npcs.Add(new NPCData { name = "Guard", gcType = "world.town.npc.TownGuard1" });
        var first = new RRConnection(1, null, null);
        var second = new RRConnection(2, null, null);
        var get = typeof(GameServer).GetMethod("GetSnapshotNpcs", BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Func<RRConnection, DungeonMazeSpawner.ProceduralDungeonSnapshot, List<GameServer.ZoneNPC>>>(server);
        var leave = Bind(server, "ClearConnZoneEntities");
        var close = Bind(server, "CloseConnectionEntityIds");
        var guard = get(first, snapshot).Single();
        if (!ReferenceEquals(guard, get(first, snapshot).Single()) || !ReferenceEquals(guard, get(second, snapshot).Single()))
            throw new InvalidOperationException("A shared room must have a single NPC identity");
        ushort[] ids = [checked((ushort)guard.Id), checked((ushort)guard.UnitBehaviorId)];
        close(first);
        if (!ids.All(NetworkEntityIdRegistry.IsReserved) || !ReferenceEquals(guard, get(second, snapshot).Single()))
            throw new InvalidOperationException("A player still in the room lost the shared NPC");
        leave(second);
        if (!ids.All(NetworkEntityIdRegistry.IsReserved))
            throw new InvalidOperationException("The outgoing NPC was recycled during the transfer");
        close(second);
        if (ids.Any(NetworkEntityIdRegistry.IsReserved))
            throw new InvalidOperationException("The last viewer leaked the NPC reservations");
    }
}
