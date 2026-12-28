using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Linq;
using DungeonRunners.Engine;
using DungeonRunners.Utilities;
using DungeonRunners.Data;
using DungeonRunners.Core;
using System.Text;
using System.Reflection;
using System.Runtime.CompilerServices;
using Org.BouncyCastle.Utilities;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Parameters;
using DungeonRunners.Gameplay;
using DungeonRunners.Database;
using DungeonRunners.Engine.Playables;
using System.Security.Cryptography;
using DungeonRunners.Combat;
using DungeonRunners.Networking.EntitySynchInfo;
using DungeonRunners.Infrastructure;

namespace DungeonRunners.Networking
{
public partial class GameServer
    {
        private bool TryResolveUseTargetMovingTargetFixedReadOnly(
            RRConnection conn, out int targetFixedX, out int targetFixedY, out string lostReason,
            bool forWeaponFacing = false)
        {
            targetFixedX = conn.UseTargetMovingTargetFixedX;
            targetFixedY = conn.UseTargetMovingTargetFixedY;
            lostReason = null;
            if (conn.UseTargetMovingFollowConnId != 0)
            {
                if (!_connections.TryGetValue(conn.UseTargetMovingFollowConnId, out var followConn) || followConn == null || !followConn.IsSpawned
                    || !string.Equals(followConn.RuntimeInstanceKey ?? "", conn.RuntimeInstanceKey ?? "", StringComparison.OrdinalIgnoreCase))
                {
                    lostReason = "follow-target-lost";
                    return false;
                }
                if (conn.ActiveUseTargetPlayerConnId == followConn.ConnId
                    && !IsPvpActionTargetAvailable(conn, followConn, conn.ActiveUseTargetFlags))
                {
                    lostReason = "follow-target-dead-or-ineligible";
                    return false;
                }
                if (conn.ActiveUseTargetPlayerConnId == followConn.ConnId)
                    ResolvePvpTargetPosition(followConn, out targetFixedX, out targetFixedY, out _);
                else
                {
                    targetFixedX = followConn.PlayerPosFixedX;
                    targetFixedY = followConn.PlayerPosFixedY;
                }
                return true;
            }
            if (conn.UseTargetMovingEntityId != 0)
            {
                var monster = CombatRuntime.Instance.GetMonster(conn.UseTargetMovingEntityId)
                           ?? CombatRuntime.Instance.GetMonsterByComponent(conn.UseTargetMovingEntityId);
                if (monster != null)
                {
                    if (!monster.IsAlive)
                    {
                        // UseTarget::States faces the target before polling the weapon.
                        // A lethal hit in the manipulator child still has a final facing
                        // update. Do not make the corpse eligible for a new action.
                        if (forWeaponFacing && Combat.WeaponUseRuntime.Instance.IsWeaponBusyOnKilledTarget(conn, monster))
                        {
                            targetFixedX = monster.PosFixedX;
                            targetFixedY = monster.PosFixedY;
                            return true;
                        }
                        lostReason = "entity-dead";
                        return false;
                    }
                    uint viewerEntityId = conn.Avatar != null ? (uint)conn.Avatar.Id : 0u;
                    if (!CombatRuntime.Instance.TryPeekMonsterClientVisiblePositionFixed(monster, viewerEntityId, out targetFixedX, out targetFixedY, out _))
                    {
                        lostReason = "entity-lost";
                        return false;
                    }
                    return true;
                }
                if (BlingGnomeRuntime.Instance.TryResolveGnomeTargetPositionFixed(conn, conn.UseTargetMovingEntityId, out targetFixedX, out targetFixedY, out string gnomeLostReason))
                {
                    return true;
                }
                lostReason = gnomeLostReason ?? "entity-lost";
                return false;
            }
            return true;
        }

        private bool TryPrepareZoneJoinRoomRuntime(
            RRConnection conn,
            string source,
            out Zone spawnZone,
            out string zoneName,
            out string instanceKey,
            out uint roomSeed,
            out uint layoutSeed)
        {
            spawnZone = null;
            zoneName = null;
            instanceKey = null;
            roomSeed = 0;
            layoutSeed = 0;

            if (conn == null || !_zones.TryGetValue(conn.CurrentZoneId, out spawnZone))
                return false;

            zoneName = spawnZone.name;
            instanceKey = GetInstanceZoneKey(conn);
            roomSeed = ResolveRuntimeZoneSeed(conn, zoneName);
            layoutSeed = ResolveZoneLayoutSeed(conn, zoneName);

            CombatRuntime.Instance.EnsureRoomRng(instanceKey, roomSeed, "zone-join-room-runtime");
            uint effectiveRoomSeed = CombatRuntime.Instance.GetRoomSeedForInstance(instanceKey);
            if (effectiveRoomSeed != 0)
                roomSeed = effectiveRoomSeed;

            Debug.LogError($"[ZONE-JOIN] Prepared room runtime before player spawn zone='{zoneName}' instance='{instanceKey}' entityManagerOpcode0CSeed=0x{roomSeed:X8} {FormatDungeonLayoutSeedForLog(zoneName, layoutSeed)} source={source ?? "unknown"}");
            return true;
        }

        private static string FormatDungeonLayoutSeedForLog(string zoneName, uint layoutSeed)
        {
            return !string.IsNullOrEmpty(zoneName) && DungeonMazeSpawner.IsProceduralZone(zoneName)
                ? $"dungeonLayoutSeed=0x{layoutSeed:X8}"
                : $"dungeonLayoutSeed=n/a(seedSlot=0x{layoutSeed:X8})";
        }

        private uint ResolveZoneConnectSeed(RRConnection conn, string zoneName)
        {
            PrepareDungeonQuestRooms(conn, zoneName);
            uint seed = ResolveDungeonLayoutSeed(conn, zoneName);
            if (conn != null)
                _pendingZoneConnectSeeds[conn.ConnId] = seed;
            return seed;
        }

        private uint ResolveZoneLayoutSeed(RRConnection conn, string zoneName)
        {
            PrepareDungeonQuestRooms(conn, zoneName);
            if (!string.IsNullOrEmpty(zoneName)
                && (DungeonMazeSpawner.IsProceduralZone(zoneName) || DungeonMazeSpawner.HasStaticEncounterData(zoneName))
                && conn != null
                && _pendingZoneConnectSeeds.TryGetValue(conn.ConnId, out uint seed))
                return seed;

            return ResolveDungeonLayoutSeed(conn, zoneName);
        }

        private uint ResolveDungeonLayoutSeed(RRConnection conn, string zoneName)
        {
            if (conn == null || string.IsNullOrEmpty(zoneName)
                || (!DungeonMazeSpawner.IsProceduralZone(zoneName) && !DungeonMazeSpawner.HasStaticEncounterData(zoneName)))
                return 0;

            string key = GetDungeonLayoutSeedKey(conn, zoneName);
            var group = GroupDirectory.Instance.GetGroupForConn(conn.ConnId);
            if (group != null && conn.InstanceId == group.GroupId)
            {
                _zoneInstanceLayoutSeeds[key] = group.InstanceSeed;
                return group.InstanceSeed;
            }

            if (_zoneInstanceLayoutSeeds.TryGetValue(key, out uint seed))
                return seed;

            seed = GenerateDungeonLayoutSeed();
            _zoneInstanceLayoutSeeds[key] = seed;
            Debug.LogError($"[LAYOUT-SEED] zone={zoneName} instance={conn.InstanceId:X8} seed=0x{seed:X8} owner={GetSoloDungeonInstanceOwnerKey(conn, zoneName)}");
            return seed;
        }

        private string GetDungeonLayoutSeedKey(RRConnection conn, string zoneName)
        {
            return $"{zoneName ?? string.Empty}_inst{conn?.InstanceId ?? 0}";
        }

        private string GetSoloDungeonInstanceOwnerKey(uint charId, string zoneName)
        {
            string owner = charId != 0 ? $"char{charId}" : "char0";
            return $"{owner}:{zoneName ?? string.Empty}";
        }

        private string GetSoloDungeonInstanceOwnerKey(RRConnection conn, string zoneName)
        {
            uint charId = conn != null ? GetCharSqlId(conn) : 0;
            if (charId != 0)
                return GetSoloDungeonInstanceOwnerKey(charId, zoneName);

            string owner = $"conn{(conn?.ConnId ?? 0)}";
            return $"{owner}:{zoneName ?? string.Empty}";
        }

        private void ReleaseDungeonInstance(string key, string zoneName, uint instanceId, string reason)
        {
            if (key != null)
                _soloDungeons.Remove(key);
            string instanceKey = $"{zoneName ?? string.Empty}_inst{instanceId}";
            _zoneInstanceLayoutSeeds.Remove(instanceKey);
            _zoneInstanceRoomSeeds.Remove(instanceKey);
            ClearWorldEntityActivationStateForInstance(instanceKey);
            ZoneSpawner.Instance.ResetZone(instanceKey);
            CombatRuntime.Instance.ClearInstanceMobs(instanceKey);
            ClearDroppedItemsForInstance(zoneName, instanceId, reason);
            Debug.LogError($"[INSTANCE-STATE] zone={zoneName ?? ""} owner={key} instance={instanceId:X8} state=forgot reason={reason ?? "unknown"}");
        }

        private bool HasRememberedSoloDungeonInstance(uint charId, string zoneName, out uint instanceId, out bool expired)
        {
            instanceId = 0;
            expired = false;
            if (charId == 0 || string.IsNullOrEmpty(zoneName))
                return false;

            string key = GetSoloDungeonInstanceOwnerKey(charId, zoneName);
            if (!_soloDungeons.TryGet(key, out instanceId))
                return false;

            if (_soloDungeons.IsExpired(key, _combatTick))
            {
                expired = true;
                ReleaseDungeonInstance(key, zoneName, instanceId, "memory-expired");
                instanceId = 0;
                return false;
            }

            _soloDungeons.Touch(key, _combatTick);
            return true;
        }

        private void LeaveDungeonInstance(RRConnection conn, string reason)
        {
            if (conn == null || string.IsNullOrEmpty(conn.CurrentZoneName) || IsPublicZone(conn.CurrentZoneName))
                return;
            string key = GetSoloDungeonInstanceOwnerKey(conn, conn.CurrentZoneName);
            if (!_soloDungeons.TryGet(key, out uint room) || room != conn.InstanceId)
            {
                if (conn.InstanceId is > 0 and < 0x80000000 && !GetConnectionInsertionOrderSnapshot().Any(other =>
                    other != conn && other.IsConnected && other.InstanceId == conn.InstanceId &&
                    string.Equals(other.CurrentZoneName, conn.CurrentZoneName, StringComparison.OrdinalIgnoreCase)))
                    ReleaseDungeonInstance(null, conn.CurrentZoneName, conn.InstanceId, reason);
                return;
            }
            _soloDungeons.Touch(key, _combatTick);
            Debug.LogError($"[INSTANCE-STATE] zone={conn.CurrentZoneName} owner={key} instance={conn.InstanceId:X8} state=touch reason={reason ?? "unknown"}");
        }

        internal bool TryResolveSoloPortalMap(RRConnection conn, string zoneName, uint instanceId, out string mapKey)
        {
            mapKey = null;
            if (instanceId == 0 || !conn.HasSavedTownPortal || conn.TownPortalInstanceId != instanceId
                || !string.Equals(conn.TownPortalZoneName, zoneName, StringComparison.OrdinalIgnoreCase)
                || GroupDirectory.Instance.GetGroupForConn(conn.ConnId) != null)
                return false;

            string owner = GetSoloDungeonInstanceOwnerKey(conn, zoneName);
            if (!_soloDungeons.TryGet(owner, out uint retained) || retained != instanceId
                || _soloDungeons.IsExpired(owner, _combatTick))
                return false;

            mapKey = $"{zoneName}_inst{retained}";
            return true;
        }

        internal bool ClearStaleSoloWaypoint(RRConnection conn, Func<RRConnection, bool> persist)
        {
            if (!conn.HasSavedTownPortal || conn.TownPortalInstanceId == 0
                || GroupDirectory.Instance.GetGroupForConn(conn.ConnId) != null
                || TryResolveSoloPortalMap(conn, conn.TownPortalZoneName, conn.TownPortalInstanceId, out _))
                return false;

            if (!persist(conn)) return false;
            ClearTownPortalCreationState(conn);
            ushort questsId = conn.QuestManagerId;
            QueueSimulationComponentUpdate(conn, questsId, () =>
                BuildWaypointDestination(conn, questsId, 0, "", WritePlayerEntitySynch));
            return true;
        }

        private uint AllocateSoloDungeonInstanceId(RRConnection conn, string zoneName)
        {
            string key = GetSoloDungeonInstanceOwnerKey(conn, zoneName);
            if (_soloDungeons.TryGet(key, out uint instanceId))
            {
                if (_soloDungeons.IsExpired(key, _combatTick))
                {
                    ReleaseDungeonInstance(key, zoneName, instanceId, "allocate-expired");
                }
                else
                {
                    _soloDungeons.Touch(key, _combatTick);
                    Debug.LogError($"[INSTANCE-STATE] zone={zoneName ?? ""} owner={key} instance={instanceId:X8} state=late-join activeSolo={_soloDungeons.Count}");
                    return instanceId;
                }
            }

            instanceId = _soloDungeons.Create(key, _combatTick);
            Debug.LogError($"[INSTANCE-STATE] zone={zoneName ?? ""} owner={key} instance={instanceId:X8} state=fresh activeSolo={_soloDungeons.Count}");
            return instanceId;
        }

        public int ResetSoloDungeonInstances(RRConnection conn) => conn == null ? 0 : SweepSoloDungeons(conn);

        private int SweepSoloDungeons(RRConnection owner)
        {
            string prefix = owner == null ? string.Empty : GetSoloDungeonInstanceOwnerKey(owner, "");
            var connections = GetConnectionInsertionOrderSnapshot();
            int resetCount = 0;
            foreach (string key in _soloDungeons.SnapshotKeys(prefix))
            {
                if (!_soloDungeons.TryGet(key, out uint instanceId)) continue;
                if (owner == null && (!_soloDungeons.IsExpired(key, _combatTick) ||
                    connections.Any(c => c.IsConnected && c.InstanceId == instanceId))) continue;
                string zoneName = key.Substring(key.IndexOf(':') + 1);
                ReleaseDungeonInstance(key, zoneName, instanceId, owner == null ? "memory-expired" : "reset-instances");
                resetCount++;
            }
            if (owner != null) ClearStaleSoloWaypoint(owner, ClearTownPortalFromDB);
            return resetCount;
        }

        private uint GenerateDungeonLayoutSeed()
        {
            byte[] bytes = new byte[4];
            using (var rng = RandomNumberGenerator.Create())
                rng.GetBytes(bytes);

            uint seed = BitConverter.ToUInt32(bytes, 0);
            return seed != 0 ? seed : 1u;
        }

        private uint ResolveRuntimeZoneSeed(RRConnection conn, string zoneName)
        {
            if (conn == null)
            {
                Debug.LogError($"[RUNTIME-SEED] conn=<null> zone={zoneName ?? "<null>"} instance=<none> state=blocked reason=missing-connection");
                return 0;
            }

            string instanceKey = GetDungeonLayoutSeedKey(conn, zoneName);
            if (_zoneInstanceRoomSeeds.TryGetValue(instanceKey, out uint cachedRoomSeed) && cachedRoomSeed != 0)
            {
                LogRuntimeZoneSeed(conn, zoneName, instanceKey, cachedRoomSeed, "cached-room-epoch");
                return cachedRoomSeed;
            }
            var group = GroupDirectory.Instance.GetGroupForConn(conn.ConnId);
            if (group != null)
            {
                if (group.EntityManagerSeed == 0)
                {
                    group.EntityManagerSeed = GenerateDungeonLayoutSeed();
                    Debug.LogError($"[RUNTIME-SEED] generated missing group entity-manager seed groupId={group.GroupId} seed=0x{group.EntityManagerSeed:X8}");
                }

                uint groupSeed = group.EntityManagerSeed != 0 ? group.EntityManagerSeed : 1u;
                _zoneInstanceRoomSeeds[instanceKey] = groupSeed;
                LogRuntimeZoneSeed(conn, zoneName, instanceKey, groupSeed, $"group-room={group.GroupId}");
                return groupSeed;
            }

            if (!_zoneInstanceRoomSeeds.TryGetValue(instanceKey, out uint seed))
            {
                seed = GenerateDungeonLayoutSeed();
                _zoneInstanceRoomSeeds[instanceKey] = seed;
                LogRuntimeZoneSeed(conn, zoneName, instanceKey, seed, "solo-new");
                return seed;
            }

            LogRuntimeZoneSeed(conn, zoneName, instanceKey, seed, "solo-cache");
            return seed;
        }

        private void LogRuntimeZoneSeed(RRConnection conn, string zoneName, string instanceKey, uint seed, string source)
        {
            string key = $"{conn.ConnId}:{zoneName ?? string.Empty}:{instanceKey}:{seed:X8}";
            if (_loggedRuntimeZoneSeeds.Add(key))
                Debug.LogError($"[RUNTIME-SEED] conn={conn.ConnId} zone={zoneName ?? "<null>"} instance='{instanceKey}' seed=0x{seed:X8} source={source}");
        }

    }
}
