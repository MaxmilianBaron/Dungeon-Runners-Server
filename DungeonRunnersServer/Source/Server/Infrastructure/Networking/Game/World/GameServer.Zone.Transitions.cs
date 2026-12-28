using System;
using System.Linq;
using DungeonRunners.Combat;
using DungeonRunners.Core;
using DungeonRunners.Engine;
using DungeonRunners.Gameplay;
using DungeonRunners.Utilities;

namespace DungeonRunners.Networking
{
    public partial class GameServer
    {
        public void ChatChangeZone(RRConnection conn, string zoneName)
        {
            if (PVPMatchmaking.Instance.GetMatchForPlayer(conn.LoginName)?.ZoneName.Equals(zoneName, StringComparison.OrdinalIgnoreCase) == true)
                HandleClientRequestRespawn(conn, zoneErrorTransfer: true);
            else
                ChangeZone(conn, zoneName, AuthoredGameplayCatalog.Entrances.GetString("preview." + zoneName, true) ?? "");
        }

        private bool ChangeZone(
            RRConnection conn,
            string targetZone,
            string spawnPoint,
            uint? forcedInstanceId = null,
            bool queueEntityRemoval = false,
            bool restoreFullHealth = false,
            int? exactSpawnFixedX = null,
            int? exactSpawnFixedY = null,
            int? exactSpawnFixedZ = null,
            int? exactSpawnHeadingFixed = null,
            bool rememberRespawnSource = false)
        {
            bool durableCommitted = false;
            try
            {
                if (!TryFindZoneByName(targetZone, out Zone zone))
                {
                    Debug.LogError($"[ZONE] target='{targetZone}' state=notFound");
                    return false;
                }
                if (!conn.CanAdvanceZoneSourceAddress)
                {
                    Debug.LogError($"[ZONE] state=blocked phase=plan target={zone.name} reason=source-address-exhausted");
                    return false;
                }

                bool hasAnyExactCoordinate = exactSpawnFixedX.HasValue || exactSpawnFixedY.HasValue || exactSpawnFixedZ.HasValue;
                bool hasExactPosition = exactSpawnFixedX.HasValue && exactSpawnFixedY.HasValue && exactSpawnFixedZ.HasValue;
                if (hasAnyExactCoordinate != hasExactPosition || restoreFullHealth && !hasExactPosition)
                {
                    Debug.LogError($"[ZONE] state=blocked phase=plan target={zone.name} reason=incomplete-exact-spawn");
                    return false;
                }

                int persistSpawnFixedX = exactSpawnFixedX ?? zone.SpawnFixedX;
                int persistSpawnFixedY = exactSpawnFixedY ?? zone.SpawnFixedY;
                int persistSpawnFixedZ = exactSpawnFixedZ ?? zone.SpawnFixedZ;
                if (!hasExactPosition
                    && !string.IsNullOrEmpty(spawnPoint)
                    && AuthoredGameplayCatalog.GetWaypointsForZone(zone.name)
                        .FirstOrDefault(waypoint => waypoint.name != null && waypoint.name.Equals(spawnPoint, StringComparison.OrdinalIgnoreCase)) is { } persistedWaypoint)
                {
                    persistSpawnFixedX = persistedWaypoint.PosFixedX;
                    persistSpawnFixedY = persistedWaypoint.PosFixedY;
                    persistSpawnFixedZ = persistedWaypoint.PosFixedZ;
                }
                if (hasExactPosition)
                {
                    PathMap targetPathMap = PathMapCatalog.Instance.GetPathMap(zone.name);
                    if (targetPathMap == null || !targetPathMap.IsWalkableFixed(persistSpawnFixedX, persistSpawnFixedY))
                    {
                        Debug.LogError($"[ZONE] state=blocked phase=plan target={zone.name} reason={(targetPathMap == null ? "missing-pathmap" : "position-not-walkable")}");
                        return false;
                    }
                }
                PlayerState respawnPlayerState = null;
                CombatPlayer respawnCombatPlayer = null;
                if (restoreFullHealth)
                {
                    respawnPlayerState = GetPlayerState(conn.ConnId.ToString());
                    if (respawnPlayerState == null)
                    {
                        Debug.LogError($"[ZONE] state=blocked phase=plan target={zone.name} reason=missing-player-state");
                        return false;
                    }
                    respawnCombatPlayer = conn.Avatar != null && conn.Avatar.Id > 0
                        ? CombatRuntime.Instance.GetPlayer((uint)conn.Avatar.Id)
                        : null;
                    if (respawnCombatPlayer == null
                        || !CombatRuntime.Instance.TryCommitPlayerAttributeModifierDeathEvent(respawnCombatPlayer, "respawn-transition"))
                    {
                        Debug.LogError($"[ZONE] state=blocked phase=respawn-modifier-persist target={zone.name}");
                        return false;
                    }
                }
                if (!TrySaveZoneTransitionSnapshot(conn, zone, persistSpawnFixedX, persistSpawnFixedY, persistSpawnFixedZ, restoreFullHealth, restoreFullHealth ? "respawn-zone" : "zone"))
                {
                    Debug.LogError($"[ZONE] state=failed phase=persist target={zone.name}");
                    return false;
                }
                durableCommitted = true;
                if (restoreFullHealth)
                {
                    respawnPlayerState.RestoreToFull(false);
                    if (respawnCombatPlayer != null)
                        respawnCombatPlayer.IsAlive = true;
                    conn.RespawnFullHPPending = true;
                }
                if (hasExactPosition)
                {
                    conn.PendingSpawnPreserveAuthoredPosition = true;
                    conn.PendingSpawnHeadingOverride = true;
                    conn.PendingSpawnFixedX = persistSpawnFixedX;
                    conn.PendingSpawnFixedY = persistSpawnFixedY;
                    conn.PendingSpawnFixedZ = persistSpawnFixedZ;
                    if (exactSpawnHeadingFixed.HasValue)
                        conn.PlayerHeadingFixed = exactSpawnHeadingFixed.Value;
                }

                ClearCombatForZoneTransition(conn, restoreFullHealth ? "respawn-transition" : "zone-transition");

                RemoveAvatarFromSourceZone(conn, queueEntityRemoval);

                Debug.LogError($"[ZONE-TRACK] ");
                Debug.LogError($"[ZONE-TRACK] CHANGEZONE START");
                Debug.LogError($"[ZONE-TRACK] conn.UpdateNumber BEFORE: {conn.UpdateNumber}");
                Debug.LogError($"[ZONE-TRACK] Target zone: {targetZone}");
                Debug.LogError($"[ZONE-TRACK] ");
                Debug.LogError($"[ZONE] ");
                Debug.LogError($"[ZONE] ZONE TRANSITION: {targetZone} @ {spawnPoint}");
                Debug.LogError($"[ZONE] ");

                SuspendZoneReplication(conn);
                Debug.LogError("[ZONE]  Cleared message queue");

                conn.PendingSpawnPoint = spawnPoint ?? "";
                Debug.LogError($"[ZONE] PendingSpawnPoint set to '{conn.PendingSpawnPoint}' for target zone {zone.name}");
                SetDestinationZone(conn, zone, allowFullHPBaseline: !hasExactPosition, rememberRespawnSource);
                if (forcedInstanceId.HasValue)
                {
                    conn.InstanceId = forcedInstanceId.Value;
                    StampRuntimeInstanceKey(conn, "pvp-match");
                    Debug.LogError($"[INSTANCE] {conn.LoginName} -> PVP MATCH '{conn.CurrentZoneName}' (forced instance {conn.InstanceId:X8})");
                }
                else
                {
                    AssignInstanceId(conn);
                }

                NotifyFriendsOfZoneTransition(conn, zone.name);

                ClearConnZoneEntities(conn);

                Debug.LogError("[ZONE]  Keeping conn.Avatar and conn.Player for entity reuse");

                uint zoneSeed = SendZoneTransitionPackets(conn, zone.name);

                if (DungeonMazeSpawner.IsProceduralZone(zone.name))
                    ZoneSpawner.Instance.BeginProceduralSnapshotPreparation(zone.name, GetInstanceZoneKey(conn), zoneSeed);

                return true;
            }
            catch (Exception ex)
            {
                if (durableCommitted)
                {
                    QuarantineCommittedPersistenceSyncFailure(conn, restoreFullHealth ? "respawn-zone-runtime" : "zone-runtime", ex);
                    return true;
                }
                Debug.LogError($"[ZONE] state=failed phase=plan-exception target={targetZone ?? ""} errorType={ex.GetType().Name} message='{ex.Message}'");
                return false;
            }
        }

        private bool ChangeZoneToPosition(
            RRConnection conn,
            string targetZone,
            int spawnFixedX,
            int spawnFixedY,
            int spawnFixedZ,
            Action afterPersistBeforeTransition = null,
            uint portalInstanceId = 0)
        {
            bool durableCommitted = false;
            try
            {
                var zone = _zoneOrder.FirstOrDefault(z => z.name.Equals(targetZone, StringComparison.OrdinalIgnoreCase));
                if (zone == null)
                {
                    Debug.LogError($"[ZONE] target='{targetZone}' state=notFound");
                    return false;
                }

                string mapKey = zone.name;
                if (portalInstanceId != 0 && !TryResolveSoloPortalMap(conn, zone.name, portalInstanceId, out mapKey))
                {
                    Debug.LogError($"[ZONE] state=blocked phase=plan target={zone.name} reason=stale-portal-instance");
                    return false;
                }
                PathMap targetPathMap = PathMapCatalog.Instance.GetPathMap(mapKey);
                if (targetPathMap == null || !targetPathMap.IsWalkableFixed(spawnFixedX, spawnFixedY))
                {
                    Debug.LogError($"[ZONE] state=blocked phase=plan target={zone.name} reason={(targetPathMap == null ? "missing-pathmap" : "position-not-walkable")}");
                    return false;
                }
                if (!conn.CanAdvanceZoneSourceAddress)
                {
                    Debug.LogError($"[ZONE] state=blocked phase=plan target={zone.name} reason=source-address-exhausted");
                    return false;
                }
                if (!TrySaveZoneTransitionSnapshot(conn, zone, spawnFixedX, spawnFixedY, spawnFixedZ, false, "zone-position"))
                {
                    Debug.LogError($"[ZONE] state=failed phase=persist target={zone.name}");
                    return false;
                }
                durableCommitted = true;
                afterPersistBeforeTransition?.Invoke();

                RemoveAvatarFromSourceZone(conn);

                Debug.LogError($"[ZONE] ");
                Debug.LogError($"[ZONE] CHECKPOINT TELEPORT: {targetZone} @ fixed ({spawnFixedX},{spawnFixedY},{spawnFixedZ})");
                Debug.LogError($"[ZONE] ");
                ClearCombatForZoneTransition(conn, "zone-position-transition");

                SuspendZoneReplication(conn);
                SetDestinationZone(conn, zone, allowFullHPBaseline: true, rememberRespawnSource: false);
                AssignInstanceId(conn);

                NotifyFriendsOfZoneTransition(conn, zone.name);

                conn.PendingPortalInstanceId = portalInstanceId;
                conn.PendingSpawnFixedX = spawnFixedX;
                conn.PendingSpawnFixedY = spawnFixedY;
                conn.PendingSpawnFixedZ = spawnFixedZ;

                ClearConnZoneEntities(conn);
                _encounterObjectSentByConn.Remove(conn.ConnId);
                _monsterSpawnSentByConn.Remove(conn.ConnId);

                SendZoneTransitionPackets(conn, zone.name);

                return true;
            }
            catch (Exception ex)
            {
                if (durableCommitted)
                {
                    QuarantineCommittedPersistenceSyncFailure(conn, "zone-position-runtime", ex);
                    return true;
                }
                Debug.LogError($"[ZONE] state=failed phase=plan-exception target={targetZone ?? ""} errorType={ex.GetType().Name} message='{ex.Message}'");
                return false;
            }
        }

        private void RemoveAvatarFromSourceZone(RRConnection conn, bool queueEntityRemoval = false)
        {
            if (conn.IsSpawned)
                BroadcastEntityRemove(conn, conn.CurrentZoneGcType, queueEntityRemoval);

            conn.IsSpawned = false;
            conn.HasLivePlayerPosition = false;
            conn.LivePlayerMovingThisFrame = false;
            ResetReflectedAvatarPosition(conn);
        }

        private void ClearCombatForZoneTransition(RRConnection conn, string reason)
        {
            BlingGnomeRuntime.Instance.SetServer(this);
            BlingGnomeRuntime.Instance.CleanupForZoneTransition(conn.ConnId);
            CancelPendingCombatForConnection(conn, preserveAttributeModifiers: true);
            ClearPvpConnectionRuntime(conn, reason, true);
            WeaponUseRuntime.Instance.ClearConnection(conn.ConnId.ToString());

            if (conn.Avatar == null || conn.Avatar.Id <= 0)
                return;

            var combat = CombatRuntime.Instance;
            uint avatarId = (uint)conn.Avatar.Id;
            combat.RemoveExternalPlayerAttributeModifiers(avatarId, reason);
            combat.UnregisterPlayer(avatarId, preserveAttributeModifiers: true);
        }

        private void SuspendZoneReplication(RRConnection conn)
        {
            conn.TickUpdatesActive = false;
            conn.AllowFlush = false;
            ClearRemoteActionRelayState(conn);
            ClearPendingPortalActivation(conn);
            ClearPendingPortalTransition(conn);
            conn.MessageQueue.Clear();
            ClearPendingCheckpointActivation(conn);
        }

        private void SetDestinationZone(RRConnection conn, Zone zone, bool allowFullHPBaseline, bool rememberRespawnSource)
        {
            conn.FullHPBaselineOnNextSpawn = allowFullHPBaseline && ShouldUseFullHPZoneBaseline(conn.CurrentZoneName, zone.name);
            if (conn.FullHPBaselineOnNextSpawn)
                Debug.LogError($"[ZONE-HP-BASELINE] full HP baseline queued: {conn.CurrentZoneName} -> {zone.name}");

            CommitZoneIdentity(conn, zone.id, zone.name, rememberRespawnSource);
            _monsterSpawnSentByConn.Remove(conn.ConnId);
            _encounterObjectSentByConn.Remove(conn.ConnId);
            GroupDirectory.Instance.UpdateMemberZone(conn.ConnId, zone.name);
            SendGroupMemberZoneState(conn);
            conn.CurrentZoneGcType = ResolveZoneGcType(zone);

            Debug.LogError($"[ZONE] CurrentZoneGcType set to: {conn.CurrentZoneGcType}");
            Debug.LogError($"[ZONE] CurrentZoneName set to: {conn.CurrentZoneName}");
        }

        private void NotifyFriendsOfZoneTransition(RRConnection conn, string zoneName)
        {
            if (!_selectedCharacter.TryGetValue(conn.LoginName, out var character))
                return;

            SocialRuntime.Instance.NotifyFriendsZoneChange(conn.LoginName, character.Name, zoneName, SendSocialViaAuth);
            SocialRuntime.Instance.PushWhoListToAll(SendSocialViaAuth);
        }

        private uint SendZoneTransitionPackets(RRConnection conn, string zoneName)
        {
            var leave = new LEWriter();
            leave.WriteByte(0x0D);
            leave.WriteByte(0x02);
            leave.WriteCString("zoneleave");
            SendCompressedA(conn, 0x01, 0x0F, leave.ToArray());
            Debug.LogError("[ZONE]  Sent DISCONNECT");

            conn.AdvanceZoneSourceAddress();
            var enter = new LEWriter();
            enter.WriteByte(0x0D);
            enter.WriteByte(0x00);
            enter.WriteCString(zoneName);
            uint zoneSeed = ResolveZoneConnectSeed(conn, zoneName);
            enter.WriteUInt32(zoneSeed);
            WriteDungeonQuestRooms(enter, conn, zoneName);
            enter.WriteUInt32(0x00);
            SendCompressedA(conn, 0x01, 0x0F, enter.ToArray());
            Debug.LogError($"[ZONE]  Sent CONNECT seed=0x{zoneSeed:X8} - waiting for client 0x06 response");
            return zoneSeed;
        }

        private void CommitZoneIdentity(RRConnection conn, uint id, string zoneName, bool rememberRespawnSource)
        {
            // Start the idle interval when leaving a floor, after the transition
            // has been accepted and while the source instance is still selected.
            LeaveDungeonInstance(conn, "zone-exit");
            if (rememberRespawnSource && !IsPublicZone(conn.CurrentZoneName) && IsPublicZone(zoneName))
                conn.ZonePortalSource = conn.CurrentZoneName;
            conn.CurrentZoneId = id;
            conn.CurrentZoneName = zoneName;
        }


        private static bool ShouldUseFullHPZoneBaseline(string fromZone, string toZone)
        {
            if (!DungeonMazeSpawner.IsProceduralZone(toZone))
                return false;
            if (DungeonMazeSpawner.IsProceduralZone(fromZone))
                return false;
            return true;
        }

        private static string ResolveZoneGcType(Zone zone)
        {
            if (zone != null && !string.IsNullOrEmpty(zone.gcType))
                return zone.gcType;
            string zoneName = zone?.name ?? "";
            if (zoneName.IndexOf("tutorial", StringComparison.OrdinalIgnoreCase) >= 0)
                return "world.tutorial";
            if (zoneName.IndexOf("town", StringComparison.OrdinalIgnoreCase) >= 0)
                return "world.town";
            if (!string.IsNullOrEmpty(zoneName))
                return "world." + zoneName;
            return "world.tutorial";
        }
    }
}
