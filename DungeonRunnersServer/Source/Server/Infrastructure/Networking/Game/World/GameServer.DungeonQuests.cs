using System;
using System.Collections.Generic;
using System.Linq;
using DungeonRunners.Gameplay;
using DungeonRunners.Utilities;

namespace DungeonRunners.Networking
{
    public partial class GameServer
    {
        private int ResolveEntrantLevel(RRConnection conn) =>
            GetActiveCharacter(conn) is { } saved
                ? DungeonRunners.Data.SavedCharacterLevel.ResolveRuntimeLevel(saved)
                : Math.Max(1, (int)conn.PlayerLevel);

        private void PrepareDungeonQuestRooms(RRConnection conn, string zoneName)
        {
            if (conn == null || (!DungeonMazeSpawner.IsProceduralZone(zoneName) && !DungeonMazeSpawner.HasStaticEncounterData(zoneName))) return;
            var eligible = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var members = new List<RRConnection> { conn };
            var group = GroupDirectory.Instance.GetGroupForConn(conn.ConnId);
            if (group != null && conn.InstanceId == group.GroupId)
                foreach (var member in group.Members)
                {
                    RRConnection other = FindConnectionById(member.ConnId);
                    if (other != null && other.IsConnected && other.ConnId != conn.ConnId) members.Add(other);
                }
            foreach (RRConnection member in members)
            {
                var state = QuestManager.Instance.GetPlayerState(member.ConnId.ToString());
                IEnumerable<string> active = state?.ActiveQuests?.Select(quest => quest.QuestId)
                    ?? GetActiveCharacter(member)?.activeQuests?.Select(quest => quest.questId)
                    ?? Enumerable.Empty<string>();
                foreach (string quest in active) eligible.Add(quest);
            }
            var required = AuthoredWorldLayout.FindWorld(zoneName).Rooms.Select(room => room.GetString("RequiredQuest", ""))
                .Where(quest => !string.IsNullOrWhiteSpace(quest) && eligible.Contains(quest));
            string key = GetDungeonLayoutSeedKey(conn, zoneName);
            int entrant = GetPlayerState(conn.ConnId.ToString())?.Level ?? ResolveEntrantLevel(conn);
            var spawner = ZoneSpawner.Instance;
            var scale = spawner.ScalingFor(key);
            if (scale == null && DungeonScaling.Resolve(zoneName, entrant) is { } initial)
            {
                string family = DungeonScaling.Family(zoneName);
                if (group != null && conn.InstanceId == group.GroupId)
                {
                    group.DungeonLevels.TryAdd(family, initial);
                    initial = group.DungeonLevels[family];
                    GroupDirectory.Instance.MarkZoneSpawned(conn.ConnId, zoneName);
                }
                else
                {
                    // Solo rooms have separate IDs, even within a single run.
                    string owner = GetSoloDungeonInstanceOwnerKey(conn, "");
                    foreach (string room in _soloDungeons.SnapshotKeys(owner + family + "_"))
                    {
                        if (_soloDungeons.IsExpired(room, _combatTick) || !_soloDungeons.TryGet(room, out uint id)) continue;
                        if (spawner.ScalingFor($"{room[owner.Length..]}_inst{id}") is not { } retained) continue;
                        initial = retained;
                        break;
                    }
                }
                scale = spawner.FreezeScaling(key, initial);
            }
            spawner.FreezeLayoutQuests(key, required, scale?.Level ?? (byte)Math.Clamp(entrant, 1, 110));
        }

        private void WriteDungeonQuestRooms(LEWriter writer, RRConnection conn, string zoneName)
        {
            IReadOnlyList<string> quests = ZoneSpawner.Instance.GetLayoutQuests(GetDungeonLayoutSeedKey(conn, zoneName));
            writer.WriteByte(checked((byte)quests.Count));
            foreach (string quest in quests)
            {
                writer.WriteByte(0xFF);
                writer.WriteCString(quest);
            }
        }
    }
}
