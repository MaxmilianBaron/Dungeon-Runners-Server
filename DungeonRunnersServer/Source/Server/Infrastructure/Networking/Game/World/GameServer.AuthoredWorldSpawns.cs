using System;
using System.Collections.Generic;
using DungeonRunners.Core;
using DungeonRunners.Gameplay;

namespace DungeonRunners.Networking
{
    public partial class GameServer
    {
        private sealed class SnapshotNpcs
        {
            public readonly List<ZoneNPC> Npcs = new();
            public readonly List<ushort> Ids = new();
            public int Viewers;
        }

        private readonly Dictionary<DungeonMazeSpawner.ProceduralDungeonSnapshot, SnapshotNpcs> _authoredNpcsBySnapshot
            = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<RRConnection, DungeonMazeSpawner.ProceduralDungeonSnapshot> _npcSnapshotByViewer = new();

        private bool TryGetAuthoredWorldSnapshot(RRConnection conn, out DungeonMazeSpawner.ProceduralDungeonSnapshot snapshot)
        {
            snapshot = null;
            if (conn == null) return false;
            if (DungeonMazeSpawner.IsProceduralZone(conn.CurrentZoneName)) return TryGetProceduralDungeonSnapshot(conn, out snapshot);
            if (!DungeonMazeSpawner.HasStaticEncounterData(conn.CurrentZoneName)) return false;
            snapshot = ZoneSpawner.Instance.GetOrCreateStaticSnapshot(conn.CurrentZoneName, GetInstanceZoneKey(conn), ResolveZoneLayoutSeed(conn, conn.CurrentZoneName));
            return snapshot != null;
        }

        private bool TryGetZoneNpcsForConnection(RRConnection conn, out List<ZoneNPC> npcs)
        {
            npcs = null;
            if (conn == null) return false;
            if (!DungeonMazeSpawner.IsProceduralZone(conn.CurrentZoneName) && !DungeonMazeSpawner.HasStaticEncounterData(conn.CurrentZoneName))
                return _zoneNPCs.TryGetValue(conn.CurrentZoneId, out npcs);
            if (!TryGetAuthoredWorldSnapshot(conn, out var snapshot)) return false;
            npcs = GetSnapshotNpcs(conn, snapshot);
            return true;
        }

        private List<ZoneNPC> GetSnapshotNpcs(RRConnection conn, DungeonMazeSpawner.ProceduralDungeonSnapshot snapshot)
        {
            lock (_generalEntityIdGate)
            {
                conn.ZoneIds.ThrowIfClosed();
                if (_npcSnapshotByViewer.TryGetValue(conn, out var previous))
                {
                    if (ReferenceEquals(previous, snapshot)) return _authoredNpcsBySnapshot[snapshot].Npcs;
                    ReleaseSnapshotNpcs(conn);
                }
                if (!_authoredNpcsBySnapshot.TryGetValue(snapshot, out var shared))
                {
                    shared = new SnapshotNpcs();
                    try
                    {
                        foreach (NPCData definition in snapshot.Npcs)
                            shared.Npcs.Add(CreateZoneNpc(definition, reservations: shared.Ids));
                    }
                    catch
                    {
                        NetworkEntityIdRegistry.ReleaseBatch(NetworkEntityIdDomain.General, shared.Ids);
                        throw;
                    }
                    _authoredNpcsBySnapshot.Add(snapshot, shared);
                }
                _npcSnapshotByViewer.Add(conn, snapshot);
                shared.Viewers++;
                return shared.Npcs;
            }
        }

        private void ReleaseSnapshotNpcs(RRConnection conn)
        {
            if (!_npcSnapshotByViewer.Remove(conn, out var snapshot)) return;
            var shared = _authoredNpcsBySnapshot[snapshot];
            if (--shared.Viewers != 0) return;
            _authoredNpcsBySnapshot.Remove(snapshot);
            // Only the final viewer can retire the shared IDs with its other zone objects.
            conn.ZoneIds.Current.AddRange(shared.Ids);
        }
    }
}
