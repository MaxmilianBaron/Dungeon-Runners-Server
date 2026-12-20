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

namespace DungeonRunners.Networking
{
    public partial class GameServer
    {
        private readonly object _generalEntityIdGate = new object();
        private int _nextGeneralEntityId = GENERAL_ENTITY_ID_MIN;

        private uint AllocateZoneEntityId(RRConnection conn)
        {
            lock (_generalEntityIdGate)
                return AllocateGeneralEntityId(conn.ZoneIds.Current);
        }

        private uint AllocateGeneralEntityId(List<ushort> reservations = null)
        {
            lock (_generalEntityIdGate)
            {
                int range = GENERAL_ENTITY_ID_MAX - GENERAL_ENTITY_ID_MIN + 1;
                int candidate = _nextGeneralEntityId;
                if (candidate < GENERAL_ENTITY_ID_MIN || candidate > GENERAL_ENTITY_ID_MAX)
                    candidate = GENERAL_ENTITY_ID_MIN;
                for (int attempt = 0; attempt < range; attempt++)
                {
                    ushort wireId = checked((ushort)candidate);
                    if (NetworkEntityIdRegistry.TryReserve(NetworkEntityIdDomain.General, wireId))
                    {
                        reservations?.Add(wireId);
                        _nextGeneralEntityId = candidate < GENERAL_ENTITY_ID_MAX ? candidate + 1 : GENERAL_ENTITY_ID_MIN;
                        return wireId;
                    }
                    candidate = candidate < GENERAL_ENTITY_ID_MAX ? candidate + 1 : GENERAL_ENTITY_ID_MIN;
                }
            }
            throw new InvalidOperationException("General entity id range is exhausted");
        }

        private void SetPreferredGeneralEntityId(uint preferredEntityId)
        {
            lock (_generalEntityIdGate)
            {
                _nextGeneralEntityId = preferredEntityId >= GENERAL_ENTITY_ID_MIN && preferredEntityId <= GENERAL_ENTITY_ID_MAX
                    ? checked((int)preferredEntityId)
                    : GENERAL_ENTITY_ID_MIN;
            }
        }

        private uint PeekGeneralEntityIdCursor()
        {
            lock (_generalEntityIdGate)
                return checked((uint)_nextGeneralEntityId);
        }

        private const byte LOOT_ID_PENDING = 1;
        private const byte LOOT_ID_ACTIVE = 2;
        private const byte LOOT_ID_RETIRED = 3;
        private readonly Dictionary<ushort, byte> _lootEntityIdStates = new Dictionary<ushort, byte>();
        private int _nextLootEntityId = LOOT_ID_MIN;
        public ushort GetNextLootEntityId()
        {
            int range = LOOT_ID_MAX - LOOT_ID_MIN + 1;
            lock (_droppedItems)
            {
                int candidate = _nextLootEntityId;
                if (candidate < LOOT_ID_MIN || candidate > LOOT_ID_MAX)
                    candidate = LOOT_ID_MIN;
                for (int attempt = 0; attempt < range; attempt++)
                {
                    ushort wireId = (ushort)candidate;
                    if (_lootEntityIdStates.TryGetValue(wireId, out byte state)
                        && state == LOOT_ID_RETIRED
                        && !_droppedItems.ContainsKey(wireId)
                        && !CombatRuntime.Instance.IsItemObjectEntity(wireId))
                    {
                        NetworkEntityIdRegistry.Release(NetworkEntityIdDomain.Loot, wireId);
                        _lootEntityIdStates.Remove(wireId);
                    }
                    if (!_lootEntityIdStates.ContainsKey(wireId)
                        && !_droppedItems.ContainsKey(wireId)
                        && NetworkEntityIdRegistry.TryReserve(NetworkEntityIdDomain.Loot, wireId))
                    {
                        _lootEntityIdStates.Add(wireId, LOOT_ID_PENDING);
                        _nextLootEntityId = candidate < LOOT_ID_MAX ? candidate + 1 : LOOT_ID_MIN;
                        return wireId;
                    }
                    candidate = candidate < LOOT_ID_MAX ? candidate + 1 : LOOT_ID_MIN;
                }
            }
            throw new InvalidOperationException("Loot entity id range is exhausted");
        }

        private void ActivateLootEntityId(ushort entityId)
        {
            lock (_droppedItems)
            {
                if (entityId < LOOT_ID_MIN || entityId > LOOT_ID_MAX
                    || !_lootEntityIdStates.TryGetValue(entityId, out byte state)
                    || state != LOOT_ID_PENDING
                    || _droppedItems.ContainsKey(entityId))
                    throw new InvalidOperationException($"Loot entity id 0x{entityId:X4} is not an exclusive pending reservation");
                _lootEntityIdStates[entityId] = LOOT_ID_ACTIVE;
            }
        }

        private void RetireLootEntityId(ushort entityId)
        {
            lock (_droppedItems)
            {
                if (_lootEntityIdStates.TryGetValue(entityId, out byte state) && state == LOOT_ID_ACTIVE)
                    _lootEntityIdStates[entityId] = LOOT_ID_RETIRED;
            }
        }

        private void CancelLootEntityIdReservation(ushort entityId)
        {
            lock (_droppedItems)
            {
                if (_lootEntityIdStates.TryGetValue(entityId, out byte state) && state == LOOT_ID_PENDING)
                {
                    _lootEntityIdStates.Remove(entityId);
                    NetworkEntityIdRegistry.Release(NetworkEntityIdDomain.Loot, entityId);
                }
            }
        }


        public List<(ushort entityId, DroppedItemInfo info)> GetDroppedItemsNearFixed(string zone, uint instanceId, int fixedX, int fixedY, int fixedZ, int radiusFixed)
        {
            var result = new List<(ushort, DroppedItemInfo)>();
            long radiusSq = ((long)radiusFixed * radiusFixed) >> 8;
            lock (_droppedItems)
            {
                foreach (ushort entityId in _droppedItemOrder)
                {
                    if (!_droppedItems.TryGetValue(entityId, out DroppedItemInfo info))
                        continue;
                    if (info.Zone != zone || info.InstanceId != instanceId) continue;
                    long dx = (long)info.PosFixedX - fixedX;
                    long dy = (long)info.PosFixedY - fixedY;
                    long dz = (long)info.PosFixedZ - fixedZ;
                    long distanceSq = ((dx * dx) >> 8) + ((dy * dy) >> 8) + ((dz * dz) >> 8);
                    if (distanceSq <= radiusSq)
                        result.Add((entityId, info));
                }
            }
            return result;
        }

        public List<(ushort entityId, DroppedItemInfo info)> GetBlingItemsNearFixed(RRConnection owner,
            int fixedX, int fixedY, int fixedZ, int radiusFixed)
        {
            var result = new List<(ushort entityId, DroppedItemInfo info)>();
            if (owner == null || radiusFixed < 0)
                return result;
            int minX = (int)(((long)fixedX - radiusFixed) >> 15);
            int maxX = (int)(((long)fixedX + radiusFixed) >> 15);
            int minY = (int)(((long)fixedY - radiusFixed) >> 15);
            int maxY = (int)(((long)fixedY + radiusFixed) >> 15);
            long radiusSquared = ((long)radiusFixed * radiusFixed) >> 8;
            var cells = new Dictionary<(int X, int Y), List<(ushort entityId, DroppedItemInfo info)>>();
            lock (_droppedItems)
            {
                for (int index = _droppedItemOrder.Count - 1; index >= 0; index--)
                {
                    ushort entityId = _droppedItemOrder[index];
                    if (!_droppedItems.TryGetValue(entityId, out DroppedItemInfo item)
                        || !DroppedItemMatchesConnection(owner, item))
                        continue;
                    int x = item.PosFixedX >> 15;
                    int y = item.PosFixedY >> 15;
                    if (x < minX || x > maxX || y < minY || y > maxY)
                        continue;
                    long dx = (long)item.PosFixedX - fixedX;
                    long dy = (long)item.PosFixedY - fixedY;
                    long dz = (long)item.PosFixedZ - fixedZ;
                    long distanceSquared = ((dx * dx) >> 8) + ((dy * dy) >> 8) + ((dz * dz) >> 8);
                    if (distanceSquared > radiusSquared)
                        continue;
                    if (!cells.TryGetValue((x, y), out var cell))
                    {
                        cell = new List<(ushort entityId, DroppedItemInfo info)>();
                        cells.Add((x, y), cell);
                    }
                    cell.Add((entityId, item));
                }
            }
            for (int x = minX; x <= maxX; x++)
                for (int y = minY; y <= maxY; y++)
                    if (cells.TryGetValue((x, y), out var cell))
                        result.AddRange(cell);
            return result;
        }

        private void MarkGoldPileSpawnsFlushed(RRConnection conn, IReadOnlyList<byte[]> messages)
        {
            for (int index = 0; index < messages.Count; index++)
            {
                byte[] message = messages[index];
                if (message == null || message.Length < 18 || message[0] != 0x01 || message[3] != 0xFF
                    || !message.AsSpan(4, 11).SequenceEqual("itemobject\0"u8)
                    || message[15] != 0x02 || message[16] != message[1] || message[17] != message[2])
                    continue;

                ushort entityId = (ushort)(message[1] | message[2] << 8);
                lock (_droppedItems)
                {
                    if (!_droppedItems.TryGetValue(entityId, out DroppedItemInfo item)
                        || !item.IsGoldDrop || !DroppedItemMatchesConnection(conn, item))
                        continue;

                    item.GoldPilePublishedZoneAddresses ??= new Dictionary<int, ushort>();
                    item.GoldPilePublishedZoneAddresses[conn.ConnId] = conn.ZoneSourceAddressId;
                }
            }
        }

        internal bool WasGoldPilePublishedTo(RRConnection conn, DroppedItemInfo item)
        {
            lock (_droppedItems)
            {
                return item.GoldPilePublishedZoneAddresses != null
                    && item.GoldPilePublishedZoneAddresses.TryGetValue(conn.ConnId, out ushort address)
                    && address == conn.ZoneSourceAddressId;
            }
        }

        public bool TryGetBlingDroppedItem(ushort entityId, out DroppedItemInfo info)
        {
            lock (_droppedItems)
                return _droppedItems.TryGetValue(entityId, out info);
        }

        private readonly HashSet<ushort> _droppedGoldAcquisitions = new HashSet<ushort>();

        private bool TryAcquireDroppedGoldTransaction(RRConnection conn, ushort entityId, uint goldAmount, string source, out DroppedItemInfo info, out uint updatedGold, int conversionRatioFixed = 0)
        {
            info = null;
            updatedGold = 0;
            if (conn == null || goldAmount == 0 || goldAmount > int.MaxValue)
                return false;
            lock (_droppedItems)
            {
                if (!_droppedItems.TryGetValue(entityId, out info)
                    || info == null
                    || !DroppedItemMatchesConnection(conn, info)
                    || !CanAcquireDroppedItem(conn, entityId, info))
                    return false;
                if (conversionRatioFixed > 0)
                {
                    if (!BlingGnomeRuntime.Instance.TryPrepareConversionItem(conn, info, conversionRatioFixed, out uint expectedGold)
                        || expectedGold != goldAmount)
                        return false;
                }
                else if (!info.IsGoldDrop || info.GoldAmount != goldAmount)
                    return false;
                if (!_droppedGoldAcquisitions.Add(entityId))
                    return false;
            }
            SavedCharacter activeCharacter = GetActiveCharacter(conn);
            if (activeCharacter == null || activeCharacter.id == 0)
            {
                lock (_droppedItems) _droppedGoldAcquisitions.Remove(entityId);
                return false;
            }
            if (CharacterRepository.HasPendingFullSnapshot(activeCharacter.id))
            {
                Debug.LogError($"[DROP-GOLD] transaction blocked source={source ?? "unknown"} characterId={activeCharacter.id} entity=0x{entityId:X4} reason=pending-full-snapshot");
                lock (_droppedItems) _droppedGoldAcquisitions.Remove(entityId);
                return false;
            }
            try
            {
                using (var db = DungeonRunners.Database.GameDatabase.GetConnection())
                using (var transaction = db.BeginTransaction())
                {
                    if (info.DbId > 0)
                    {
                        using (var deleteDrop = db.CreateCommand())
                        {
                            deleteDrop.Transaction = transaction;
                            deleteDrop.CommandText = "DELETE FROM dropped_items WHERE id = @id";
                            deleteDrop.Parameters.AddWithValue("@id", info.DbId);
                            if (deleteDrop.ExecuteNonQuery() != 1)
                                throw new InvalidDataException($"Persistent drop {info.DbId} was not deleted exactly once");
                        }
                    }
                    using (var updateGold = db.CreateCommand())
                    {
                        updateGold.Transaction = transaction;
                        updateGold.CommandText = "UPDATE characters SET gold = gold + @amount WHERE id = @id AND gold >= 0 AND gold <= @maxCurrent";
                        updateGold.Parameters.AddWithValue("@amount", (int)goldAmount);
                        updateGold.Parameters.AddWithValue("@id", (int)activeCharacter.id);
                        updateGold.Parameters.AddWithValue("@maxCurrent", int.MaxValue - (int)goldAmount);
                        if (updateGold.ExecuteNonQuery() != 1)
                            throw new InvalidDataException($"Character {activeCharacter.id} gold increment was not applied exactly once");
                    }
                    using (var readGold = db.CreateCommand())
                    {
                        readGold.Transaction = transaction;
                        readGold.CommandText = "SELECT gold FROM characters WHERE id = @id";
                        readGold.Parameters.AddWithValue("@id", (int)activeCharacter.id);
                        object persistedGold = readGold.ExecuteScalar();
                        if (persistedGold == null || persistedGold == DBNull.Value)
                            throw new InvalidDataException($"Character {activeCharacter.id} gold is missing after increment");
                        long persistedGoldValue = Convert.ToInt64(persistedGold);
                        if (persistedGoldValue < 0 || persistedGoldValue > int.MaxValue)
                            throw new InvalidDataException($"Character {activeCharacter.id} gold is outside the persistent range after increment: {persistedGoldValue}");
                        updatedGold = (uint)persistedGoldValue;
                    }
                    transaction.Commit();
                }
            }
            catch (Exception ex)
            {
                Debug.LogError($"[DROP-GOLD] transaction failed source={source ?? "unknown"} characterId={activeCharacter.id} entity=0x{entityId:X4} dbId={info.DbId} amount={goldAmount} message='{ex.Message}'");
                lock (_droppedItems) _droppedGoldAcquisitions.Remove(entityId);
                return false;
            }

            activeCharacter.gold = updatedGold;
            if (_playerStates.TryGetValue(conn.ConnId.ToString(), out PlayerState state))
                state.Gold = updatedGold;
            if (info.DbId > 0)
                _dbIdToEntityId.Remove(info.DbId);
            bool removedFromWorld = RemoveDroppedItemWithLifetime(entityId, out DroppedItemInfo removedItem);
            lock (_droppedItems) _droppedGoldAcquisitions.Remove(entityId);
            if (!removedFromWorld || !ReferenceEquals(removedItem, info))
                Debug.LogError($"[DROP-GOLD] world removal mismatch source={source ?? "unknown"} characterId={activeCharacter.id} entity=0x{entityId:X4} removed={removedFromWorld}");
            return true;
        }

        public bool BlingGnomeAcquireItemAsGold(RRConnection conn, ushort entityId, uint goldAmount, int conversionRatioFixed = 0)
        {
            if (!TryAcquireDroppedGoldTransaction(conn, entityId, goldAmount, "bling-gnome", out DroppedItemInfo info, out uint updatedGold, conversionRatioFixed))
                return false;

            bool sentDespawn = false;
            foreach (var other in GetConnectionInsertionOrderSnapshot())
            {
                if (other == null || !other.IsSpawned) continue;
                if (!DroppedItemMatchesConnection(other, info)) continue;
                SendDespawnEntity(other, entityId);
                sentDespawn = true;
            }

            if (!sentDespawn && conn != null)
                SendDespawnEntity(conn, entityId);

            QueueBlingGoldUpdate(conn, goldAmount, (owner, packet) =>
                TryWritePlayerEntitySynch(owner, packet, EntitySynchInfoContext.PlayerActionResponse, "BLING-GOLD"));
            Debug.LogError($"[BLING-GOLD] transaction committed characterId={GetCharSqlId(conn)} entity=0x{entityId:X4} dbId={info.DbId} amount={goldAmount} total={updatedGold}");
            return true;
        }

        // Despawn is already queued for every observer. The owner also receives
        // the committed amount, with HP sampled in the same frame as the despawn.
        internal static bool QueueBlingGoldUpdate(RRConnection conn, uint amount, Func<RRConnection, LEWriter, bool> writeSynch)
        {
            return QueueSynchronizedComponentUpdate(conn, conn.UnitContainerId, BuildGoldPickup(amount), writeSynch);
        }

        // Keep the committed payload fixed. Only sample HP when the outgoing frame is built.
        internal static bool QueueSynchronizedComponentUpdate(RRConnection conn, ushort componentId,
            byte[] payload, Func<RRConnection, LEWriter, bool> writeSynch)
        {
            if (payload == null || payload.Length == 0 || writeSynch == null)
                return false;
            return QueueSimulationComponentUpdate(conn, componentId, () =>
            {
                var packet = new LEWriter();
                packet.WriteByte(0x35);
                packet.WriteUInt16(componentId);
                packet.WriteBytes(payload);
                if (!writeSynch(conn, packet))
                    throw new InvalidOperationException($"Failed to synchronize component {componentId}");
                return packet.ToArray();
            });
        }

        public void BlingGnomeSpawnGoldPile(RRConnection conn, int posFixedX, int posFixedY, int posFixedZ, uint goldAmount)
        {
            ushort entityId = GetNextLootEntityId();
            int headingFixed = ConsumeItemAddToWorldHeading($"bling-gold:{conn?.LoginName}:{entityId}");
            var goldInfo = new DroppedItemInfo
            {
                Item = null,
                DbId = 0,
                Zone = conn.CurrentZoneName ?? "",
                ZoneId = conn.CurrentZoneId,
                InstanceId = conn.InstanceId,
                RuntimeInstanceKey = conn.RuntimeInstanceKey ?? "",
                PosFixedX = posFixedX,
                PosFixedY = posFixedY,
                PosFixedZ = posFixedZ,
                HeadingFixed = headingFixed,
                PlayerLevel = 1,
                DroppedBy = conn.LoginName ?? "",
                OwnerCharacterId = GetCharSqlId(conn),
                OwnerName = ResolveCharacterName(conn),
                IsGoldDrop = true,
                GoldAmount = goldAmount
            };
            StoreDroppedItemWithLifetime(entityId, goldInfo);
            SendGoldPileSpawnPacket(conn, entityId, goldInfo);
            Debug.LogError($"[BLING-GOLD] Created gold pile 0x{entityId:X4} worth {goldAmount}g at fixed ({posFixedX},{posFixedY},{posFixedZ})");
        }

        public uint GetItemGoldValue(DroppedItemInfo item)
        {
            if (item == null)
                throw new ArgumentNullException(nameof(item));
            if (item.IsGoldDrop)
            {
                if (item.GoldAmount == 0)
                    throw new InvalidDataException("Bling Gnome gold drop has no currency value");
                return item.GoldAmount;
            }
            if (item.Item == null)
                throw new InvalidDataException("Bling Gnome conversion item has no item payload");
            return RPGSettings.CalculateNativeItemValue(item.Item, item.PlayerLevel, false);
        }

        private Dictionary<string, Dictionary<ushort, string>> _playerComponentTypes = new Dictionary<string, Dictionary<ushort, string>>();
        private readonly Dictionary<string, ushort> _playerUnitContainerComponentIds = new Dictionary<string, ushort>();
        private const uint RETURN_TOWN_PORTAL_LIFETIME_TICKS = 150u;
        private readonly List<(ushort EntityId, string ZoneGcType, uint InstanceId, uint DueTick)> _pendingReturnTownPortalDespawns = new List<(ushort, string, uint, uint)>();
        private readonly object _portalEntityIdGate = new object();
        private readonly HashSet<ushort> _reservedPortalEntityIds = new HashSet<ushort>();
        private int _nextPortalEntityId = PORTAL_ID_MIN;

        private Dictionary<string, ushort> _playerSkillsComponentId = new Dictionary<string, ushort>();
        private Dictionary<string, uint> _playerAvatarEntityId = new Dictionary<string, uint>();
        private Dictionary<string, uint> _playerNextSkillEntityId = new Dictionary<string, uint>();
        private Dictionary<long, ushort> _dbIdToEntityId = new Dictionary<long, ushort>();

        public ushort GetNextEntityId()
        {
            return checked((ushort)AllocateGeneralEntityId());
        }

        private bool TryAllocatePortalEntityId(out ushort entityId)
        {
            entityId = 0;
            if (!TryAllocatePortalEntityIds(1, out ushort[] entityIds))
                return false;
            entityId = entityIds[0];
            return true;
        }

        private bool TryAllocatePortalEntityIds(int count, out ushort[] entityIds)
        {
            entityIds = Array.Empty<ushort>();
            int range = PORTAL_ID_MAX - PORTAL_ID_MIN + 1;
            if (count <= 0 || count > range)
                return false;
            lock (_portalEntityIdGate)
            {
                if (count > range - _reservedPortalEntityIds.Count)
                    return false;
                int candidate = _nextPortalEntityId;
                if (candidate < PORTAL_ID_MIN || candidate > PORTAL_ID_MAX)
                    candidate = PORTAL_ID_MIN;
                var selected = new List<ushort>(count);
                for (int attempt = 0; attempt < range && selected.Count < count; attempt++)
                {
                    ushort wireId = (ushort)candidate;
                    if (!_reservedPortalEntityIds.Contains(wireId)
                        && !_portalEntities.ContainsKey(wireId)
                        && !NetworkEntityIdRegistry.IsReserved(wireId))
                        selected.Add(wireId);
                    candidate = candidate < PORTAL_ID_MAX ? candidate + 1 : PORTAL_ID_MIN;
                }
                if (selected.Count != count)
                    return false;
                if (!NetworkEntityIdRegistry.TryReserveBatch(NetworkEntityIdDomain.Portal, selected))
                    return false;
                foreach (ushort wireId in selected)
                    _reservedPortalEntityIds.Add(wireId);
                _nextPortalEntityId = candidate;
                entityIds = selected.ToArray();
                return true;
            }
        }

        private void ReleasePortalEntityId(ushort entityId)
        {
            lock (_portalEntityIdGate)
            {
                if (_reservedPortalEntityIds.Remove(entityId))
                    NetworkEntityIdRegistry.Release(NetworkEntityIdDomain.Portal, entityId);
            }
        }
        public uint GetPlayerAvatarId(string loginName) => _connections.SpawnedAvatarId(loginName);

        public GCObject GetSelectedCharacter(string loginName)
        {
            if (!string.IsNullOrEmpty(loginName) && _selectedCharacter.TryGetValue(loginName, out var ch))
                return ch;
            return null;
        }

        public IEnumerable<RRConnection> AllConnectedConnections()
        {
            foreach (var conn in GetConnectionInsertionOrderSnapshot())
            {
                if (!conn.IsConnected || string.IsNullOrEmpty(conn.LoginName)) continue;
                yield return conn;
            }
        }

        public bool HasOtherPlayerWithSameNativeGroupInWorld(RRConnection owner)
        {
            if (owner == null || !owner.IsConnected || !owner.IsSpawned)
                return false;
            uint ownerGroupId = GroupDirectory.Instance.GetGroupForConn(owner.ConnId)?.GroupId ?? 0;
            string ownerInstanceKey = RoomRuntime.NormalizeInstanceKey(owner.RuntimeInstanceKey);
            foreach (RRConnection other in GetConnectionInsertionOrderSnapshot())
            {
                if (other == null
                    || ReferenceEquals(other, owner)
                    || !other.IsConnected
                    || !other.IsSpawned
                    || !string.Equals(RoomRuntime.NormalizeInstanceKey(other.RuntimeInstanceKey), ownerInstanceKey, StringComparison.OrdinalIgnoreCase))
                    continue;
                uint otherGroupId = GroupDirectory.Instance.GetGroupForConn(other.ConnId)?.GroupId ?? 0;
                if (otherGroupId == ownerGroupId)
                    return true;
            }
            return false;
        }

        public IEnumerable<RRConnection> GetConnectedMemberConnsForPosse(uint posseId)
        {
            if (posseId == 0) yield break;
            foreach (var conn in GetConnectionInsertionOrderSnapshot())
            {
                if (!conn.IsConnected || string.IsNullOrEmpty(conn.LoginName)) continue;
                var savedCharacter = GetActiveCharacter(conn);
                if (savedCharacter != null && savedCharacter.posseId == posseId) yield return conn;
            }
        }

        private void SendPosseStateForCharacter(RRConnection conn, uint characterId,
            Action<RRConnection, byte, byte, byte[]> sendCompressed)
        {
            try
            {
                var savedChar = GetActiveCharacter(conn);
                if (savedChar == null || savedChar.id != characterId)
                    savedChar = CharacterRepository.GetCharacter(characterId);
                if (savedChar != null && savedChar.posseId != 0)
                {
                    var posse = PosseRepository.GetPosse(savedChar.posseId);
                    if (posse != null)
                    {
                        var memberNames = PosseRepository.MemberNames(posse.Id);
                        var members = new List<(uint, string, bool)>(memberNames.Count);
                        using (var dbConn = GameDatabase.GetConnection())
                        using (var reader = GameDatabase.ExecuteReader(dbConn,
                            "SELECT id, name FROM characters WHERE posse_id = @pid ORDER BY id",
                            ("@pid", (int)posse.Id)))
                        {
                            while (reader.Read())
                            {
                                uint memberCharacterId = (uint)reader.GetInt32(0);
                                string characterName = reader.GetString(1);
                                members.Add((memberCharacterId, characterName, memberCharacterId == posse.FounderCharacterId));
                            }
                        }
                        Debug.LogError($"[POSSE-LOGIN] Restoring posse '{posse.Name}' id={posse.Id} ({members.Count} members) for {savedChar.name}");
                        PosseRuntime.Instance.SendCachedPosseFull(conn, characterId, posse, members, sendCompressed, this);
                        return;
                    }
                    Debug.LogError($"[POSSE-LOGIN] character id={characterId} has posse_id={savedChar.posseId} but row missing  falling back to no-posse state");
                }
                Debug.LogError($"[POSSE-LOGIN] character id={characterId} has no posse  skipping cache push so Tad button reads 'eligible'");
            }
            catch (Exception ex)
            {
                Debug.LogError($"[POSSE-LOGIN] sendPosseStateForCharacter state=failed message='{ex.Message}'");
            }
        }


        private void OnMonsterSpawned(Monster monster)
        {
            ApplyServerReconstructionScaling(monster);
            Debug.LogError($"[COMBAT] monster='{monster.Name}' spawnedId={monster.EntityId} behaviorId={monster.BehaviorId}");
            WirePacketTally.RegisterMonster(
                (ushort)monster.EntityId, (ushort)monster.BehaviorId,
                (ushort)monster.SkillsId, (ushort)monster.ManipulatorsId,
                (ushort)monster.ModifiersId);
            if (monster.Summoner != null)
                foreach (RRConnection recipient in GetConnectionInsertionOrderSnapshot())
                    if (recipient.IsConnected && recipient.IsSpawned && CombatRuntime.Instance.MatchesInstance(monster, recipient.RuntimeInstanceKey))
                        SendMonsterToClient(recipient, monster, true);
        }

        private Dictionary<uint, int> _monsterOwnerConnId = new Dictionary<uint, int>();

        private void OnMonsterDespawned(Monster monster)
        {
            if (monster == null) return;
            uint entityId = monster.EntityId;
            _clientActionInputs.CancelSummon(entityId);
            _monsterBehaviorSchedule.CancelEntity(entityId);
            var packet = CombatPackets.BuildMonsterDespawnPacket(entityId);
            foreach (RRConnection zoneConn in GetConnectionInsertionOrderSnapshot())
            {
                if (zoneConn == null || !zoneConn.IsConnected || !zoneConn.IsSpawned) continue;
                if (!string.Equals(zoneConn.RuntimeInstanceKey, monster.InstanceKey, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (IsUseTargetingMonster(zoneConn, monster))
                    zoneConn.ActiveUseTargetRemoved = true;
                if (!_monsterSpawnSentByConn.TryGetValue(zoneConn.ConnId, out HashSet<uint> sentMonsters) || !sentMonsters.Remove(entityId))
                    continue;
                SendCompressedA(zoneConn, 0x01, 0x0f, packet);
            }
            _monsterOwnerConnId.Remove(entityId);
            _pendingMonsterDeathExperience.Remove(entityId);
            _finalizedMonsterKills.Remove(entityId);
        }

        private bool TryClaimStockUnitDeathExperience(
            Monster monster,
            out (Monster monster, int experienceF32, uint sourceLevel, string source) death)
        {
            death = default;
            if (monster == null || !monster.DeathLifecycleActive || !monster.OnDeadDispatched
                || monster.IsAlive || CombatRuntime.Instance.PeekMonsterCurrentHPWire(monster) != 0
                || monster.DeathExperienceDispatched)
                return false;

            _pendingMonsterDeathExperience.Remove(monster.EntityId, out var pending);
            string source = ReferenceEquals(pending.monster, monster) ? pending.source : "StockUnit::onDead";
            death = (monster, ResolveStockUnitOnDeadExperienceF32(monster), monster.Level, source);
            monster.DeathExperienceDispatched = true;
            return death.experienceF32 > 0;
        }

        private void OnStockUnitDead(Monster monster)
        {
            if (!TryClaimStockUnitDeathExperience(monster, out var pending))
                return;

            List<uint> entityOrder = CombatRuntime.Instance.GetEntityOrderSnapshot();
            var admittedRecipients = new List<(CombatPlayer Player, RRConnection Conn, int DistanceSquaredF32)>();
            for (int entityIndex = entityOrder.Count - 1; entityIndex >= 0; entityIndex--)
            {
                uint playerEntityId = entityOrder[entityIndex];
                CombatPlayer combatPlayer = CombatRuntime.Instance.GetPlayer(playerEntityId);
                if (combatPlayer == null || combatPlayer.PlayerState == null)
                    continue;

                RRConnection conn = FindConnectionByAvatarEntityId(playerEntityId);
                if (!TryAdmitHeroOnAddExperience(conn, combatPlayer, monster, pending.sourceLevel, out int distanceSquaredF32, out string rejectReason))
                {
                    Debug.LogError($"[XP-ONDEAD] player={conn?.LoginName ?? combatPlayer.Name ?? "unknown"} monster={monster.Name}#{monster.EntityId} experienceF32={pending.experienceF32} effectiveXP=0 distanceSquaredF32={distanceSquaredF32} result={rejectReason} source={pending.source}");
                    continue;
                }

                admittedRecipients.Add((combatPlayer, conn, distanceSquaredF32));
            }

            int recipients = 0;
            foreach (var admitted in admittedRecipients)
            {
                CombatPlayer combatPlayer = admitted.Player;
                RRConnection conn = admitted.Conn;
                int distanceSquaredF32 = admitted.DistanceSquaredF32;

                PlayerState playerState = combatPlayer.PlayerState;
                int experienceF32 = ResolveGroupExperienceF32(pending.experienceF32, conn, admittedRecipients, out uint groupId, out uint groupLevelTotal, out uint groupPlayerLevel);
                uint effectiveXP = ResolveHeroOnAddExperience(conn, monster, playerState, experienceF32, pending.sourceLevel);
                if (effectiveXP == 0)
                {
                    Debug.LogError($"[XP-ONDEAD] player={conn.LoginName} monster={monster.Name}#{monster.EntityId} experienceF32={experienceF32} effectiveXP=0 distanceSquaredF32={distanceSquaredF32} groupId={groupId} groupLevelTotal={groupLevelTotal} groupPlayerLevel={groupPlayerLevel} result=zero source={pending.source}");
                    continue;
                }

                int oldLevel = playerState.Level;
                uint oldHPWire = playerState.CurrentHPWire;
                uint oldMaxHPWire = playerState.MaxHPWire;
                bool leveled;
                lock (conn.SendLock)
                {
                    leveled = playerState.AddExperience(effectiveXP, _ =>
                        RecalculateHotbarPassiveBonuses(conn, GetActiveCharacter(conn), sendModifiers: false));
                }
                if (!SavePlayerLevel(conn))
                {
                    QuarantineCommittedPersistenceSyncFailure(conn, "kill-experience-save", new InvalidOperationException("kill experience could not be persisted"));
                    continue;
                }
                lock (conn.SendLock)
                {
                    CommitPlayerHPTruth(conn, playerState, leveled ? "LEVEL-UP-ONDEAD" : "KILL-XP-ONDEAD", playerState.CurrentHPWire, false, false);
                }
                uint nextThreshold = PlayerState.GetClientThreshold(playerState.Level + 1);
                Debug.LogError($"[XP-LEDGER] phase=StockUnit::onDead player={conn.LoginName} gained={effectiveXP} total={playerState.Experience} level={oldLevel}->{playerState.Level} nextThreshold={nextThreshold} experienceF32={experienceF32} maxHP={playerState.MaxHPWire / 256} curHP={playerState.CurrentHPWire / 256} leveled={leveled} groupId={groupId} groupLevelTotal={groupLevelTotal} groupPlayerLevel={groupPlayerLevel}");
                Debug.LogError($"[KILL-XP] phase=StockUnit::onDead monster={monster.Name} experienceF32={experienceF32} effectiveXP={effectiveXP} sourceLevel={pending.sourceLevel} level={oldLevel}->{playerState.Level}{(leveled ? " LEVELUP" : "")} HP={oldHPWire}->{playerState.CurrentHPWire}/{playerState.MaxHPWire} maxHP={oldMaxHPWire}->{playerState.MaxHPWire} distanceSquaredF32={distanceSquaredF32} groupId={groupId} groupLevelTotal={groupLevelTotal} groupPlayerLevel={groupPlayerLevel} source={pending.source}");
                recipients++;
            }

            Debug.LogError($"[XP-ONDEAD] monster={monster.Name}#{monster.EntityId} experienceF32={pending.experienceF32} recipients={recipients} source={pending.source}");
        }

        private int ResolveGroupExperienceF32(
            int experienceF32,
            RRConnection recipientConn,
            IReadOnlyList<(CombatPlayer Player, RRConnection Conn, int DistanceSquaredF32)> admittedRecipients,
            out uint groupId,
            out uint groupLevelTotal,
            out uint groupPlayerLevel)
        {
            groupId = 0;
            groupLevelTotal = 0;
            groupPlayerLevel = 0;
            if (experienceF32 <= 0 || recipientConn == null)
                return experienceF32;

            Group group = GroupDirectory.Instance.GetGroupForConn(recipientConn.ConnId);
            if (group == null)
                return experienceF32;

            groupId = group.GroupId;
            foreach (var admitted in admittedRecipients)
            {
                if (admitted.Conn == null || admitted.Player == null || admitted.Player.PlayerState == null)
                    continue;
                Group candidateGroup = GroupDirectory.Instance.GetGroupForConn(admitted.Conn.ConnId);
                if (candidateGroup == null || candidateGroup.GroupId != group.GroupId)
                    continue;

                uint playerLevel = checked((uint)Math.Max(1, admitted.Player.PlayerState.Level));
                groupLevelTotal = checked(groupLevelTotal + playerLevel);
                if (admitted.Conn.ConnId == recipientConn.ConnId)
                    groupPlayerLevel = playerLevel;
            }

            if (groupLevelTotal <= groupPlayerLevel || groupPlayerLevel == 0)
                return experienceF32;

            return checked((int)(((long)experienceF32 * groupPlayerLevel) / groupLevelTotal));
        }

        private void OnStockUnitRespawned(Monster monster)
        {
            if (monster != null)
                _finalizedMonsterKills.Remove(monster.EntityId);
        }

        private bool TryAdmitHeroOnAddExperience(RRConnection conn, CombatPlayer player, Monster source, uint sourceLevel, out int distanceSquaredF32, out string rejectReason)
        {
            distanceSquaredF32 = 0;
            rejectReason = "invalid";
            if (conn == null || !conn.IsConnected || !conn.IsSpawned || conn.Avatar == null || player == null || player.PlayerState == null)
                return false;
            if (IsZoneSpawnInvulnerabilityActive(conn))
            {
                rejectReason = "experience-immunity";
                return false;
            }
            if (!string.Equals(RoomRuntime.NormalizeInstanceKey(player.InstanceKey), RoomRuntime.NormalizeInstanceKey(source.InstanceKey), StringComparison.OrdinalIgnoreCase))
            {
                rejectReason = "world";
                return false;
            }
            if (!player.IsAlive)
            {
                rejectReason = "dead";
                return false;
            }
            int playerLevel = player.PlayerState.Level;
            if (playerLevel >= GCDatabase.Instance.GetRequiredKnobInt("MaxLevel"))
            {
                rejectReason = "max-level";
                return false;
            }
            distanceSquaredF32 = WorldEntityDistanceToSquaredF32(
                source.PosFixedX,
                source.PosFixedY,
                source.PosFixedZ,
                player.PosFixedX,
                player.PosFixedY,
                player.PosFixedZ);
            if (distanceSquaredF32 >= 0x049DA400)
            {
                rejectReason = "distance";
                return false;
            }
            if (unchecked((int)sourceLevel) <= playerLevel - 5)
            {
                rejectReason = "source-level";
                return false;
            }
            rejectReason = "admitted";
            return true;
        }

        private static int WorldEntityDistanceToSquaredF32(int sourceX, int sourceY, int sourceZ, int targetX, int targetY, int targetZ)
        {
            int dx = unchecked(sourceX - targetX);
            int dy = unchecked(sourceY - targetY);
            int dz = unchecked(sourceZ - targetZ);
            int xSquaredF32 = Fixed32Multiply(dx, dx);
            int ySquaredF32 = Fixed32Multiply(dy, dy);
            int zSquaredF32 = Fixed32Multiply(dz, dz);
            return unchecked(unchecked(xSquaredF32 + ySquaredF32) + zSquaredF32);
        }

        private List<RRConnection> GetMonsterInstanceRecipients(uint entityId)
        {
            var recipients = new List<RRConnection>();
            if (!_monsterOwnerConnId.TryGetValue(entityId, out int ownerConnId)) return recipients;
            if (!_connections.TryGetValue(ownerConnId, out var ownerConn) || ownerConn == null) return recipients;
            foreach (var conn in GetConnectionInsertionOrderSnapshot())
            {
                if (conn == null || !conn.IsConnected) continue;
                if (conn.InstanceId != ownerConn.InstanceId) continue;
                if (!string.Equals(conn.CurrentZoneGcType, ownerConn.CurrentZoneGcType, StringComparison.OrdinalIgnoreCase)) continue;
                recipients.Add(conn);
            }
            return recipients;
        }

        internal List<RRConnection> GetInstanceRecipients(RRConnection origin)
        {
            var recipients = new List<RRConnection>();
            if (origin == null) return recipients;
            foreach (var conn in GetConnectionInsertionOrderSnapshot())
            {
                if (conn == null || !conn.IsConnected || !conn.IsSpawned || !conn.AllowFlush) continue;
                if (conn.InstanceId != origin.InstanceId) continue;
                if (!string.Equals(conn.CurrentZoneGcType, origin.CurrentZoneGcType, StringComparison.OrdinalIgnoreCase)) continue;
                recipients.Add(conn);
            }
            return recipients;
        }

        private void OnMonsterAttackResolved(Monster monster, CombatTarget target, bool damaged, uint hpWire)
        {
            if (target.Player != null)
                HandlePlayerDamageResolved(monster, target.Player, damaged, hpWire, damaged ? "MON-ATTACK-RESOLVE-HIT" : "MON-ATTACK-RESOLVE-NO-DAMAGE");
            else
                HandleMonsterTargetDamageResolved(monster, target.Monster, damaged, hpWire);
        }

        private void OnPlayerDamageResolved(Monster monster, CombatPlayer target, bool damaged, uint hpWire, string source)
        {
            HandlePlayerDamageResolved(monster, target, damaged, hpWire, string.IsNullOrWhiteSpace(source) ? (damaged ? "PLAYER-DAMAGE-RESOLVE-HIT" : "PLAYER-DAMAGE-RESOLVE-NO-DAMAGE") : source);
        }

        // A component's HP suffix describes the simulation just before the client
        // processes its message. Build it in the writer phase, after intervening ticks.
        internal static bool QueueSimulationComponentUpdate(RRConnection conn, ushort componentId, Func<byte[]> build)
        {
            if (conn?.Avatar == null || componentId == 0 || conn.PortalClientEntityEpochClosing)
                return false;

            uint avatarId = conn.Avatar.Id;
            string instanceKey = ResolveConnectionInstanceKey(conn);
            conn.MessageQueue.EnqueueDeferred(() =>
            {
                if (conn.Avatar?.Id != avatarId || conn.PortalClientEntityEpochClosing
                    || !IsPendingConnectionInstanceCurrent(conn, instanceKey))
                    return Array.Empty<byte>();
                return build();
            }, componentId: componentId);
            return true;
        }

        internal static bool QueuePlayerStunAction(RRConnection conn, ushort componentId,
            CombatRuntime.PlayerStunActionResolved action, Func<byte[]> build)
        {
            // SpellKnockBackEffect and the incoming interrupt both call doInterruptLocal.
            // If recovery blocks the effect, the packet has its own chance on receipt.
            // Neither attempt may queue a displacement beyond the current recovery.
            bool knockback = action.ActionClassId == 0x0A;
            bool blocked = knockback && conn != null && conn.Knockback.BlocksActions;
            if (!QueueSimulationComponentUpdate(conn, componentId, blocked ? DeliverInterrupt : build))
                return false;
            if (knockback && !blocked)
                conn.Knockback.Schedule(action.HeadingWire, action.StrengthWire);
            return true;

            byte[] DeliverInterrupt()
            {
                var packet = build();
                if (packet is { Length: > 0 })
                    conn.Knockback.Schedule(action.HeadingWire, action.StrengthWire);
                return packet;
            }
        }

        private void OnPlayerStunActionResolved(Monster monster, CombatPlayer target, CombatRuntime.PlayerStunActionResolved action)
        {
            if (target == null || action == null)
                return;
            RRConnection targetConn = null;
            foreach (var conn in GetConnectionInsertionOrderSnapshot())
            {
                if (conn == null || !conn.IsConnected || conn.Avatar == null) continue;
                if (conn.Avatar.Id != target.EntityId) continue;
                targetConn = conn;
                break;
            }
            if (targetConn == null)
            {
                Debug.LogError($"[PLAYER-STUN-ACTION] not-sent reason=missing-target-connection player={target.Name}#{target.EntityId} action={action.ActionClassName} actionId=0x{action.ActionClassId:X2}");
                return;
            }
            ushort componentId = targetConn.UnitBehaviorId != 0 ? (ushort)targetConn.UnitBehaviorId : targetConn.BehaviorComponentId;
            if (componentId == 0)
            {
                Debug.LogError($"[PLAYER-STUN-ACTION] not-sent reason=missing-behavior-component player={target.Name}#{target.EntityId} action={action.ActionClassName} actionId=0x{action.ActionClassId:X2}");
                return;
            }
            // Weapon damage interrupts the local action before the next weapon frame.
            // The later component update passes through the same recovery gate.
            if (action.ActionClassId == 0x0C && action.EffectFamily == "Unit::onApplyDamage")
                StartPlayerStun(targetConn, _combatTick);

            QueuePlayerStunAction(targetConn, componentId, action, () =>
            {
                if (!ResolveEntitySynchInfoForComponent(targetConn, componentId, 0x04, EntitySynchInfoContext.PlayerActionResponse,
                    target.EntityId, "PLAYER-STUN-ACTION", out EntitySynchInfoDecision decision))
                {
                    Debug.LogError($"[PLAYER-STUN-ACTION] not-sent reason={decision.Reason} entity={target.EntityId}");
                    return Array.Empty<byte>();
                }
                ResolvedEntitySynchInfo info = decision.ToResolved(target.EntityId, componentId, 0x04, "PLAYER-STUN-ACTION");
                byte[] packet = CombatPackets.BuildPlayerStunActionPacket(componentId, action.ActionClassId, action.HeadingWire, action.StrengthWire, info);
                Debug.LogError($"[PLAYER-STUN-ACTION] entity={target.EntityId} action={action.ActionClassName} heading={action.HeadingWire} strengthWire={action.StrengthWire} tick={_combatTick}");
                return StripClientEntityStreamEnvelope(packet);
            });
        }

        private void OnPlayerModifierNetworkEvent(Monster monster, CombatTarget target, CombatRuntime.PlayerModifierNetworkEvent mod)
        {
            if (target?.Monster != null)
            {
                SendMonsterTargetModifier(target.Monster, mod);
                return;
            }
            if (target == null || mod == null)
                return;
            RRConnection targetConn = null;
            foreach (var conn in GetConnectionInsertionOrderSnapshot())
            {
                if (conn == null || !conn.IsConnected || conn.Avatar == null) continue;
                if (conn.Avatar.Id != target.EntityId) continue;
                targetConn = conn;
                break;
            }
            if (targetConn == null)
            {
                Debug.LogError($"[PLAYER-MODIFIER-PACKET] not-sent reason=missing-target-connection player={target.Name}#{target.EntityId} add={mod.Add} gc={mod.GCType ?? ""} id={mod.ModifierId}");
                return;
            }
            ushort componentId = targetConn.ModifiersId != 0 ? targetConn.ModifiersId : targetConn.ModifiersComponentId;
            if (componentId == 0)
            {
                Debug.LogError($"[PLAYER-MODIFIER-PACKET] not-sent reason=missing-modifiers-component player={target.Name}#{target.EntityId} add={mod.Add} gc={mod.GCType ?? ""} id={mod.ModifierId}");
                return;
            }
            byte subtype = mod.Add ? (byte)0x00 : (byte)0x01;
            string packetName = mod.Add ? "PLAYER-MODIFIER-ADD" : "PLAYER-MODIFIER-REMOVE";
            QueuePlayerModifierUpdate(targetConn, componentId, mod, () =>
            {
                if (!ResolveEntitySynchInfoForComponent(targetConn, componentId, subtype, EntitySynchInfoContext.PlayerActionResponse,
                    target.EntityId, packetName, out EntitySynchInfoDecision decision))
                {
                    Debug.LogError($"[PLAYER-MODIFIER-PACKET] not-sent reason=entity-synch-info-decision player={target.Name}#{target.EntityId} add={mod.Add} gc={mod.GCType ?? ""} id={mod.ModifierId} decision={decision.Reason ?? "none"}");
                    return null;
                }
                ResolvedEntitySynchInfo entitySynchInfo = decision.ToResolved(target.EntityId, componentId, subtype,
                    $"{packetName} sourceFunction={mod.SourceFunction ?? "Modifiers::processUpdate"}");
                string lifecycle = mod.Lifecycle != null && mod.Lifecycle.HasClientLocalLifecycle
                    ? $"visual={mod.Lifecycle.Visual ?? ""} initSound={mod.Lifecycle.InitSound ?? ""} initEffect={mod.Lifecycle.InitEffect ?? ""} removeEffect={mod.Lifecycle.RemoveEffect ?? ""} overlay={mod.Lifecycle.OverlayIcon ?? ""} overlayDuration={mod.Lifecycle.OverlayDuration}"
                    : "none";
                Debug.LogError($"[PLAYER-MODIFIER-PACKET] built=true packet={packetName} monster={monster?.Name ?? "monster"}#{monster?.EntityId ?? 0} player={target.Name}#{target.EntityId} component=0x{componentId:X4} gc={mod.GCType ?? ""} id={mod.ModifierId} level={mod.Level} power={mod.PowerLevel} duration={mod.DurationTicks} sourceIsSelf={mod.SourceIsSelf} replace={mod.Replace} hp={entitySynchInfo.HPWire} skill={mod.SkillPath ?? ""} effect={mod.EffectPath ?? ""} lifecycle={lifecycle} source={mod.Source ?? "unknown"} sourceFunction={mod.SourceFunction ?? "Modifiers::processUpdate"}");
                return entitySynchInfo;
            });
        }

        internal static bool QueuePlayerModifierUpdate(RRConnection conn, ushort componentId,
            CombatRuntime.PlayerModifierNetworkEvent mod, Func<ResolvedEntitySynchInfo?> resolve)
        {
            // Keep the original modifier even if it expires before the outgoing frame.
            bool add = mod.Add;
            string type = mod.GCType;
            uint id = mod.ModifierId, power = mod.PowerLevel, duration = mod.DurationTicks;
            byte level = mod.Level, self = mod.SourceIsSelf;
            return QueueSimulationComponentUpdate(conn, componentId, () =>
            {
                if (resolve() is not ResolvedEntitySynchInfo sync)
                    return Array.Empty<byte>();
                byte[] packet = add
                    ? CombatPackets.BuildPlayerModifierAddPacket(componentId, type, id, level, power, duration, self, sync)
                    : CombatPackets.BuildPlayerModifierRemovePacket(componentId, id, sync);
                return StripClientEntityStreamEnvelope(packet);
            });
        }

        private void OnPlayerAttributeModifierRemoved(CombatPlayer target, PlayerState.AttributeModifierRemoval removal)
        {
            if (target == null || removal == null || string.IsNullOrWhiteSpace(removal.ModifierType))
                return;
            foreach (RRConnection conn in GetConnectionInsertionOrderSnapshot())
            {
                if (conn == null || conn.Avatar == null || conn.Avatar.Id != target.EntityId || string.IsNullOrWhiteSpace(conn.LoginName))
                    continue;
                if (string.Equals(removal.ModifierType, QUEST_XP_BONUS_MODIFIER_GC_TYPE, StringComparison.OrdinalIgnoreCase))
                {
                    uint characterId = GetCharSqlId(conn);
                    if (characterId == 0 || !CharacterRepository.TryDeleteCharacterModifier(characterId, QUEST_XP_BONUS_MODIFIER_GC_TYPE, "modifier-runtime-remove"))
                    {
                        QuarantineCommittedPersistenceSyncFailure(conn, "quest-xp-modifier-remove", new InvalidOperationException("quest XP modifier durable removal failed"));
                        return;
                    }
                }
                UntrackModifier(conn.LoginName, removal.ModifierType);
                Debug.LogError($"[ACTIVE-MODIFIERS] lifecycle-remove player={target.Name}#{target.EntityId} modifier={removal.ModifierType} source={removal.Source ?? "unknown"} sourceFunction={removal.SourceFunction ?? "Modifiers::processRemoveModifier@0x00502390"}");
                return;
            }
        }

        private bool OnPlayerAttributeModifiersRemovingForDeath(CombatPlayer target, string source)
        {
            if (target?.PlayerState == null)
                return false;
            foreach (RRConnection conn in GetConnectionInsertionOrderSnapshot())
            {
                if (conn == null || conn.Avatar == null || conn.Avatar.Id != target.EntityId)
                    continue;
                var modifierIds = _unitContainer?.GetRemoveOnDeathModifierIds(conn)?.ToList() ?? new List<uint>();
                if (target.PlayerState.HasRemoveOnDeathAttributeModifier(QUEST_XP_BONUS_MODIFIER_GC_TYPE))
                    modifierIds.Add(QUEST_XP_BONUS_MODIFIER_ID);
                modifierIds = modifierIds.Distinct().ToList();
                if (modifierIds.Count == 0)
                    return true;
                uint characterId = GetCharSqlId(conn);
                if (characterId != 0
                    && CharacterRepository.TryDeleteCharacterModifiers(characterId, modifierIds, source ?? "modifier-death"))
                {
                    _unitContainer?.CommitRemoveOnDeathModifierRuntime(conn, modifierIds);
                    return true;
                }
                QuarantineCommittedPersistenceSyncFailure(conn, "modifier-death-remove", new InvalidOperationException("remove-on-death modifier durable removal failed"));
                return false;
            }
            return false;
        }

        private bool RestorePersistedQuestXPBonusModifier(RRConnection conn)
        {
            if (conn == null)
                return false;
            uint characterId = GetCharSqlId(conn);
            if (characterId == 0
                || !CharacterRepository.TryHasCharacterModifier(characterId, QUEST_XP_BONUS_MODIFIER_GC_TYPE, out bool exists))
                return false;
            if (!exists)
                return true;
            if (!TryMaterializeQuestXPBonusModifier(conn, out _))
                return false;
            RecordModifierSent(conn.LoginName, QUEST_XP_BONUS_MODIFIER_GC_TYPE, QUEST_XP_BONUS_MODIFIER_ID,
                level: 0, powerLevel: 0, duration: 0, sourceIsSelf: 1);
            return true;
        }

        private void HandlePlayerDamageResolved(Monster monster, CombatPlayer target, bool damaged, uint hpWire, string source)
        {
            if (target == null) return;
            RRConnection targetConn = null;
            foreach (var conn in GetConnectionInsertionOrderSnapshot())
            {
                if (conn == null || !conn.IsConnected || conn.Avatar == null) continue;
                if (conn.Avatar.Id != target.EntityId) continue;
                targetConn = conn;
                break;
            }

            if (targetConn == null) return;
            uint entitySynchInfoHP = hpWire;
            bool attackClientVisible = monster != null && monster.AttackClientVisible;
            bool clientContact = monster != null && monster.AttackContactOnly;
            bool attackPending = monster != null && monster.AttackPending;
            bool hitResolved = monster != null && monster.AttackHitResolved;
            Debug.LogError($"[PLAYER-HP-TRUTH] RESOLVE monster={monster?.Name ?? "unknown"}#{monster?.EntityId ?? 0} player={target.Name} damaged={damaged} serverHP={entitySynchInfoHP} clientVisible={attackClientVisible} clientContact={clientContact} pending={attackPending} hitResolved={hitResolved} source={source ?? "unknown"}");
            PlayerState state = GetPlayerState(targetConn.ConnId.ToString());
            if (damaged)
            {
                if (state != null)
                    CommitPlayerHPTruth(targetConn, state, source, entitySynchInfoHP, false, false);
                else
                    RecordPlayerHPKnown(targetConn, source, entitySynchInfoHP);
                if (entitySynchInfoHP == 0 || hpWire == 0)
                    HandleLocalPlayerDeath(targetConn, monster, target, entitySynchInfoHP);
                else
                    Debug.LogError($"[PLAYER-HP-TRUTH] DAMAGE source={source} player={target.Name} hp={entitySynchInfoHP / 256f:F2}");
            }
            else
            {
                Debug.LogError($"[PLAYER-HP-TRUTH] NO-DAMAGE source={source} player={target.Name} keepEntitySynchInfoHP={(state != null ? state.EntitySynchInfoHP / 256f : entitySynchInfoHP / 256f):F2}");
            }
        }

        private void HandleLocalPlayerDeath(RRConnection conn, Monster monster, CombatPlayer target, uint hpWire)
        {
            if (conn == null) return;
            if (BlingGnomeRuntime.Instance.HasGnome(conn.ConnId))
                BlingGnomeRuntime.Instance.DespawnGnome(conn, (c, d, t, b) => SendCompressedA(c, d, t, b), playDeathAnim: false);
            InterruptPlayerSkills(conn, _combatTick, "player-death", TargetActionEnd.Interrupted);
            ClearUseTarget(conn);
            Combat.WeaponUseRuntime.Instance.ClearConnection(conn.ConnId.ToString());
            if (conn.Avatar != null)
                CombatRuntime.Instance.SetPlayerActiveClientAttack((uint)conn.Avatar.Id, false);

            ushort componentId = conn.UnitBehaviorId != 0 ? (ushort)conn.UnitBehaviorId : conn.BehaviorComponentId;
            if (componentId == 0)
            {
                Debug.LogError($"[PLAYER-DEATH] Missing player behavior component player={conn.LoginName ?? conn.ConnId.ToString()} hp={hpWire}");
                return;
            }

            var playerDeathControlMessage = new LEWriter();
            playerDeathControlMessage.WriteByte(0x07);
            if (!WriteClientControlUpdate(conn, playerDeathControlMessage, componentId, false, "PLAYER-DEATH-CONTROL", hpWire))
            {
                Debug.LogError($"[PLAYER-DEATH] Dropped local control release player={conn.LoginName ?? conn.ConnId.ToString()} component=0x{componentId:X4} hp={hpWire}");
                return;
            }
            playerDeathControlMessage.WriteByte(0x06);

            QueueClientEntityStream(conn, playerDeathControlMessage.ToArray());
            conn.OwnerUnitBehaviorMoverMode = UnitMover.StoppedMode;
            SyncReflectedAvatarCombatPosition(conn);
            BroadcastPlayerDeath(conn);
            Debug.LogError($"[PLAYER-DEATH] Sent local control release player={target?.Name ?? conn.LoginName ?? conn.ConnId.ToString()} monster={monster?.Name ?? "unknown"}#{monster?.EntityId ?? 0} component=0x{componentId:X4} hp={hpWire}");
        }

        private ushort ResolveRemoteAvatarEntityId(RRConnection recipient, RRConnection targetOwnerConn, uint canonicalTargetId)
        {
            if (recipient != null && CombatRuntime.Instance.GetMonster(canonicalTargetId) != null)
                return checked((ushort)canonicalTargetId);
            if (recipient == null || targetOwnerConn == null) return 0;
            if (recipient.ConnId == targetOwnerConn.ConnId) return (ushort)canonicalTargetId;
            if (_remoteAvatarIds.TryGetValue(recipient.LoginName, out var avatarMap)
                && avatarMap.TryGetValue(targetOwnerConn.LoginName, out ushort remoteAvatarTargetId))
                return remoteAvatarTargetId;
            EnsureReplicaEntityIds(targetOwnerConn);
            return targetOwnerConn.ReplicaAvatarId;
        }

        public ushort ResolveRemoteAvatarEntityIdForViewer(RRConnection recipient, RRConnection targetOwnerConn)
        {
            if (recipient == null || targetOwnerConn == null)
                return 0;
            uint canonicalTargetId = GetPlayerAvatarId(targetOwnerConn.LoginName);
            if (canonicalTargetId == 0 && targetOwnerConn.Avatar != null && targetOwnerConn.Avatar.Id > 0)
                canonicalTargetId = (uint)targetOwnerConn.Avatar.Id;
            if (canonicalTargetId == 0 || canonicalTargetId > ushort.MaxValue)
                return 0;
            return ResolveRemoteAvatarEntityId(recipient, targetOwnerConn, canonicalTargetId);
        }

        private sealed class EncounterObjectTickSnapshot
        {
            public readonly List<RRConnection> Connections = new List<RRConnection>();
        }

        private Dictionary<string, EncounterObjectTickSnapshot> BuildEncounterObjectTickSnapshots()
        {
            var snapshots = new Dictionary<string, EncounterObjectTickSnapshot>(StringComparer.OrdinalIgnoreCase);
            foreach (RRConnection conn in GetConnectionInsertionOrderSnapshot())
            {
                if (conn == null || !conn.IsConnected || !conn.IsSpawned || !conn.AllowFlush || !conn.TickUpdatesActive || conn.Avatar == null)
                    continue;
                string instanceKey = RoomRuntime.NormalizeInstanceKey(conn.RuntimeInstanceKey);
                if (string.IsNullOrEmpty(instanceKey) || !ZoneSpawner.Instance.HasEncounterObjects(instanceKey))
                    continue;
                if (!snapshots.TryGetValue(instanceKey, out EncounterObjectTickSnapshot snapshot))
                {
                    snapshot = new EncounterObjectTickSnapshot();
                    snapshots[instanceKey] = snapshot;
                }
                snapshot.Connections.Add(conn);
            }
            return snapshots;
        }

        private void TickEncounterObjectForEntity(uint entityId, uint simulationTick, Dictionary<string, EncounterObjectTickSnapshot> snapshots)
        {
            if (snapshots == null
                || !CombatRuntime.Instance.TryGetEncounterObjectInstanceKey(entityId, out string instanceKey)
                || !snapshots.TryGetValue(instanceKey, out EncounterObjectTickSnapshot snapshot))
                return;

            var players = new List<CombatPlayer>(snapshot.Connections.Count);
            foreach (RRConnection instanceConnection in snapshot.Connections)
            {
                CombatPlayer player = CombatRuntime.Instance.GetPlayer((uint)instanceConnection.Avatar.Id);
                if (player != null)
                    players.Add(player);
                else
                    Debug.LogError($"[ENCOUNTER-OBJECT] entity={entityId} conn={instanceConnection.ConnId} state=missing-combat-player position=excluded");
            }
            List<Monster> newly = ZoneSpawner.Instance.UpdateEncounterObject(entityId, instanceKey, players);
            if (newly == null || newly.Count == 0)
                return;

            foreach (Monster monster in newly)
            {
                monster.AggroTriggered = false;
                monster.State = MonsterState.Idle;
                monster.TargetId = 0;
                foreach (RRConnection instanceConnection in snapshot.Connections)
                    SendMonsterToClient(instanceConnection, monster, true);
            }
            Debug.LogError($"[ENCOUNTER-OBJECT] tick={simulationTick} entity={entityId} replicated={newly.Count} conns={snapshot.Connections.Count} instance='{instanceKey}' sourceFunction=EncounterObject::update+SendMonsterToClient");
        }

        private readonly Dictionary<int, HashSet<uint>> _encounterObjectSentByConn = new Dictionary<int, HashSet<uint>>();
        private readonly Dictionary<int, HashSet<uint>> _monsterSpawnSentByConn = new Dictionary<int, HashSet<uint>>();

        private void ReassignMonsterOwnership(RRConnection conn)
        {
            var owned = _monsterOwnerConnId.Where(e => e.Value == conn.ConnId).Select(e => e.Key).ToList();
            foreach (uint entityId in owned)
            {
                Monster monster = CombatRuntime.Instance.GetMonster(entityId);
                RRConnection next = null;
                if (monster != null)
                {
                    foreach (var other in GetConnectionInsertionOrderSnapshot())
                    {
                        if (other == null || other == conn || !other.IsSpawned || !other.IsConnected) continue;
                        if (!string.Equals(other.RuntimeInstanceKey, monster.InstanceKey, StringComparison.OrdinalIgnoreCase)) continue;
                        next = other;
                        break;
                    }
                }
                if (next != null)
                    _monsterOwnerConnId[entityId] = next.ConnId;
                else
                    _monsterOwnerConnId.Remove(entityId);
            }
        }

        private bool EnsureEncounterObject(RRConnection conn, Monster monster, bool queueForTickFlush)
        {
            if (string.IsNullOrWhiteSpace(monster.EncounterGroupKey))
                return true;
            if (!ZoneSpawner.Instance.TryGetEncounterObjectEntityId(monster.InstanceKey, monster.EncounterGroupKey, out uint encId))
            {
                Debug.LogError($"[ENCOUNTER-OBJECT-SPAWN] group='{monster.EncounterGroupKey}' instance='{monster.InstanceKey}' monster={monster.EntityId} state=missing-root");
                return false;
            }
            monster.EncounterObjectEntityId = encId;
            if (!_encounterObjectSentByConn.TryGetValue(conn.ConnId, out var sent))
            {
                sent = new HashSet<uint>();
                _encounterObjectSentByConn[conn.ConnId] = sent;
            }
            if (sent.Contains(encId))
                return true;
            if (!ZoneSpawner.Instance.TryGetEncounterObjectSpawnSnapshot(monster.InstanceKey, encId, false,
                out int posFixedX, out int posFixedY, out int posFixedZ, out int headingFixed))
                return false;
            byte[] encounterObjectPacket = CombatPackets.BuildEncounterObjectSpawnPacket(encId, posFixedX, posFixedY, posFixedZ, headingFixed);
            if (queueForTickFlush)
            {
                if (!QueueClientEntityStream(conn, encounterObjectPacket))
                    return false;
            }
            else
                SendToClient(conn, encounterObjectPacket);
            sent.Add(encId);
            Debug.LogError($"[ENCOUNTER-OBJECT-SPAWN] encId={encId} group='{monster.EncounterGroupKey}' instance='{monster.InstanceKey}' posFixed8=({posFixedX},{posFixedY},{posFixedZ}) conn={conn.ConnId} sourceFunction=EncounterObject::writeInit@0x562B40");
            return true;
        }

        private bool QueueDeferredEncounterObjectRootSnapshot(RRConnection conn, uint encounterObjectId, string instanceKey)
        {
            if (conn == null || encounterObjectId == 0 || !conn.IsConnected || !conn.IsSpawned)
                return false;
            if (!_encounterObjectSentByConn.TryGetValue(conn.ConnId, out HashSet<uint> sent))
            {
                sent = new HashSet<uint>();
                _encounterObjectSentByConn[conn.ConnId] = sent;
            }
            if (sent.Contains(encounterObjectId))
                return true;
            if (!ZoneSpawner.Instance.TryGetEncounterObjectSpawnSnapshot(
                instanceKey,
                encounterObjectId,
                true,
                out int posFixedX,
                out int posFixedY,
                out int posFixedZ,
                out int headingFixed))
                return false;
            byte[] packet = CombatPackets.BuildEncounterObjectSpawnPacket(encounterObjectId, posFixedX, posFixedY, posFixedZ, headingFixed);
            if (!QueueClientEntityStream(conn, packet))
                return false;
            sent.Add(encounterObjectId);
            Debug.LogError($"[ENCOUNTER-OBJECT-SPAWN] encId={encounterObjectId} instance='{instanceKey}' posFixed=({posFixedX},{posFixedY},{posFixedZ}) headingFixed={headingFixed} conn={conn.ConnId} phase=room-writer sourceFunction=ServerEntityManager::writeInitMessages@0x005DF6F0->EncounterObject::writeInit@0x00562B40");
            return true;
        }

        private bool EnsureMonsterSpawnQueuedForRecipient(RRConnection recipient, Monster monster, string source)
        {
            if (recipient == null || monster == null || !recipient.IsConnected || !recipient.IsSpawned)
                return false;
            if (_monsterSpawnSentByConn.TryGetValue(recipient.ConnId, out HashSet<uint> sentMonsters)
                && sentMonsters.Contains(monster.EntityId))
                return true;

            SendMonsterToClient(recipient, monster, true);
            bool queued = _monsterSpawnSentByConn.TryGetValue(recipient.ConnId, out sentMonsters)
                && sentMonsters.Contains(monster.EntityId);
            Debug.LogError($"[MON-LIFECYCLE] source={source} entity={monster.EntityId} behavior={monster.BehaviorId} conn={recipient.ConnId} action={(queued ? "spawn-before-update" : "block-update")} sourceFunction=ClientEntityManager::processComponentUpdate@0x005DB520");
            return queued;
        }

        public void SendMonsterToClient(RRConnection conn, Monster monster)
        {
            SendMonsterToClient(conn, monster, true);
        }

        private void SendMonsterToClient(RRConnection conn, Monster monster, bool queueForTickFlush)
        {
            if (!_monsterSpawnSentByConn.TryGetValue(conn.ConnId, out var sentMonsters))
            {
                sentMonsters = new HashSet<uint>();
                _monsterSpawnSentByConn[conn.ConnId] = sentMonsters;
            }
            if (sentMonsters.Contains(monster.EntityId))
            {
                Debug.LogError($"[SPAWN-DEDUP] entity={monster.EntityId} name='{monster.Name}' conn={conn.ConnId} state=already-sent");
                return;
            }
            ushort targetId = 0;
            ushort summonOwnerId = ResolveCombatSummonOwnerForViewer(conn, monster);
            if (monster.Summoner != null && summonOwnerId == 0)
                return;
            if (!EnsureEncounterObject(conn, monster, queueForTickFlush))
                return;
            if (!ResolveEntitySynchInfoForComponent(conn, (ushort)monster.BehaviorId, 0x04, EntitySynchInfoContext.EntityInitPrimer, monster.EntityId, "SPAWN-PKT", out EntitySynchInfoDecision spawnDecision)
                || (spawnDecision.Flags & 0x02) == 0)
            {
                spawnDecision = ResolveMonsterRuntimeHPDecision(monster, "SPAWN-PKT", spawnDecision.Reason);
            }
            byte[] packet = CombatPackets.BuildMonsterSpawnPacket(
                monster,
                monster.BehaviorId,
                monster.SkillsId,
                monster.ManipulatorsId,
                monster.ModifiersId,
                targetId,
                summonOwnerId,
                spawnDecision.ToResolved(monster.EntityId, monster.BehaviorId, 0x04, "SPAWN-PKT")
            );
            if (queueForTickFlush)
            {
                if (!QueueClientEntityStream(conn, packet))
                    return;
            }
            else
                SendToClient(conn, packet);
            sentMonsters.Add(monster.EntityId);
            if (!_monsterOwnerConnId.ContainsKey(monster.EntityId))
                _monsterOwnerConnId[monster.EntityId] = conn.ConnId;
            if (conn.Avatar != null)
                CombatRuntime.Instance.ResetMonsterClientVisiblePositionFixed(monster, (uint)conn.Avatar.Id, monster.PosFixedX, monster.PosFixedY, "SPAWN-PKT-COMMIT");
            EntitySynchInfoAuthority.Instance.RecordMonsterOutboundHP(monster, spawnDecision.HPWire, "SPAWN-PKT");

            Debug.LogError($"[SPAWN] Monster {monster.Name} spawned with RNG seed 0x{monster.RngSeed:X8}");

        }





        void Start()
        {
            try
            {
                StartGameRuntime();
            }
            catch (Exception ex)
            {
                StartupLog.Failure("Game runtime", ex.Message);
                Debug.LogError($"[SERVER-STARTUP] state=fatal component=GameServer message='{ex.Message}'");
                Application.Quit();
                throw;
            }
        }

        private void StartGameRuntime()
        {

            CombatRuntime.Instance.SetNextClientEntityUpdateTick(checked(_combatTick + (uint)(CLIENT_ENTITY_MESSAGE_RATIO + 1)));

            RandomStreams.EnsureGlobalStaticSeededFromTime64("GameServer.Start");
            Database.GameDatabase.Initialize();
            Database.CharacterRepository.HasPendingPvpJournalFence = HasPendingPvpResultJournalFence;
            Database.CharacterRepository.HasAnyPendingPvpJournalFence = () => _pendingPvpResultJournal.Count != 0;
            RestorePendingPvpResultJournal();
            RestorePendingDisconnectedCharacterSpool();
            Gameplay.PVPMatchmaking.Instance.PersistEndedMatch = PersistPvpMatchResultOutbox;
            DrainPendingPvpMatchResults();
            StartupLog.Ready("Databases", "runtime.db | authored.db | cache.db");
            ServerSettings.Load();
            StartServer();

            Debug.LogError("[MEMBER] Using accounts.is_member column (1=member, 0=free)");
            DungeonRunners.Networking.DRLog.InitFromConfig();
            bool packageCatalogLoaded = DungeonRunners.Data.PackageCatalog.Instance.LoadFromAssets();
            if (!packageCatalogLoaded
                || DungeonRunners.Data.PackageCatalog.Instance.GcTextDocumentCount != DungeonRunners.Data.PackageCatalog.Instance.ManifestGcTextDocs)
                throw new InvalidDataException("Database authored package GC catalog is incomplete");
            DungeonRunners.Data.GCDatabase.Instance.Load();
            DungeonRunners.Data.DescriptorCatalog.Instance.BuildFromGCDatabase(DungeonRunners.Data.GCDatabase.Instance);
            DungeonRunners.Data.DescriptorCatalog.Instance.RunStartupCheck();
            WorldCollision.Instance.RunStartupCheck();

            DungeonRunners.Data.ItemStatDatabase.Instance.Load();
            AuthoredGameplayCatalog.LoadAll();
            Database.GameDatabase.ValidateDerivedCaches();
            Combat.SpellDatabase.Initialize();
            DungeonMazeSpawner.RunStartupManifestCheck();
            GCObjectGeneratorTable.Instance.Initialize();
            WorldEntitySpawner.Instance.Initialize();

            ClassConfig.Load();
            FallbackAudit.RunStartupCoverage();


            LoadZones();
            _unitContainer = new UnitContainer(this);
            _equipment = new Equipment(this);
            CombatRuntime.Instance.OnMonsterSpawned += OnMonsterSpawned;
            CombatRuntime.Instance.ResolveMonsterDifficulty = ResolveSpawnDifficulty;
            CombatRuntime.Instance.OnPlayerWeaponSkillHit += OnPlayerWeaponSkillHit;
            CombatRuntime.Instance.OnPlayerHitEvent += OnPlayerFriendlySummonHit;
            CombatRuntime.Instance.OnMonsterDespawned += OnMonsterDespawned;
            CombatRuntime.Instance.OnStockUnitDead += OnStockUnitDead;
            CombatRuntime.Instance.OnStockUnitRespawned += OnStockUnitRespawned;
            CombatRuntime.Instance.OnMonsterAttackStarted += OnMonsterAttackStarted;
            CombatRuntime.Instance.OnMonsterFollowReachedNearStop += OnMonsterFollowReachedNearStop;
            CombatRuntime.Instance.OnMonsterAttackResolved += OnMonsterAttackResolved;
            CombatRuntime.Instance.OnPlayerDamageResolved += OnPlayerDamageResolved;
            CombatRuntime.Instance.OnPlayerStunActionResolved += OnPlayerStunActionResolved;
            CombatRuntime.Instance.OnPlayerFearResolved += OnPlayerFearResolved;
            CombatRuntime.Instance.OnPlayerModifierNetworkEvent += OnPlayerModifierNetworkEvent;
            CombatRuntime.Instance.OnPlayerAttributeModifierRemoved += OnPlayerAttributeModifierRemoved;
            CombatRuntime.Instance.OnPlayerAttributeModifiersRemovingForDeath += OnPlayerAttributeModifiersRemovingForDeath;
            CombatRuntime.Instance.OnMonsterFollowRequested += HandleMonsterFollowRequested;
            DungeonRunners.Talkback.TalkbackServer.Instance.ResolveMemberFlag = userId =>
            {
                foreach (var memberConn in GetConnectionInsertionOrderSnapshot())
                {
                    if (memberConn == null || string.IsNullOrEmpty(memberConn.LoginName)) continue;
                    if (GetCharSqlId(memberConn) != (uint)userId) continue;
                    return !IsPlayerFree(memberConn.LoginName);
                }
                return true;
            };
            StartupLog.Ready("Game data", $"zones={_zones.Count} creatures={AuthoredGameplayCatalog.Creatures.Count} skills={AuthoredGameplayCatalog.Skills.Count}");
            InitializeTownNPCs();
            InitializeZonePortals();
            InitializeZoneCheckpoints();
            QuestManager.Instance.SetSendCallback(SendCompressedA);
            QuestManager.Instance.SetEntitySynchCallback(WritePlayerEntitySynch);
            QuestManager.Instance.SetPlayerContextCallback(GetPlayerState);
            QuestManager.Instance.SetZoneQuestGiversCallback(conn =>
                TryGetZoneNpcsForConnection(conn, out List<ZoneNPC> npcs)
                    ? npcs.Select(npc => npc.GCClass)
                    : Enumerable.Empty<string>());
            QuestManager.Instance.SetItemObjectiveCallbacks(CountQuestItems, GetQuestItemRequiredQuantity);

            CompleteServerStartup();
        }

        void OnDestroy()
        {
            if (CombatRuntime.Instance.ResolveMonsterDifficulty == ResolveSpawnDifficulty)
                CombatRuntime.Instance.ResolveMonsterDifficulty = null;
            CombatRuntime.Instance.OnMonsterSpawned -= OnMonsterSpawned;
            CombatRuntime.Instance.OnMonsterDespawned -= OnMonsterDespawned;
            DungeonRunners.Talkback.TalkbackServer.Instance.ResolveMemberFlag = null;
            CombatRuntime.Instance.OnMonsterAttackStarted -= OnMonsterAttackStarted;
            CombatRuntime.Instance.OnMonsterFollowReachedNearStop -= OnMonsterFollowReachedNearStop;
            CombatRuntime.Instance.OnMonsterAttackResolved -= OnMonsterAttackResolved;
            CombatRuntime.Instance.OnPlayerWeaponSkillHit -= OnPlayerWeaponSkillHit;
            CombatRuntime.Instance.OnPlayerHitEvent -= OnPlayerFriendlySummonHit;
            CombatRuntime.Instance.OnStockUnitDead -= OnStockUnitDead;
            CombatRuntime.Instance.OnStockUnitRespawned -= OnStockUnitRespawned;
            CombatRuntime.Instance.OnPlayerDamageResolved -= OnPlayerDamageResolved;
            CombatRuntime.Instance.OnPlayerStunActionResolved -= OnPlayerStunActionResolved;
            CombatRuntime.Instance.OnPlayerFearResolved -= OnPlayerFearResolved;
            CombatRuntime.Instance.OnPlayerModifierNetworkEvent -= OnPlayerModifierNetworkEvent;
            CombatRuntime.Instance.OnPlayerAttributeModifierRemoved -= OnPlayerAttributeModifierRemoved;
            CombatRuntime.Instance.OnPlayerAttributeModifiersRemovingForDeath -= OnPlayerAttributeModifiersRemovingForDeath;
            CombatRuntime.Instance.OnMonsterFollowRequested -= HandleMonsterFollowRequested;
            StopServer();
        }

        private bool IsPortal(ushort entityId, out ZonePortal portal)
        {
            bool found = _portalEntities.TryGetValue(entityId, out portal);
            Debug.LogError($"[IS-PORTAL] entityId=0x{entityId:X4} found={found} count={_portalEntities.Count}");
            if (!found)
                Debug.LogError($"[IS-PORTAL] knownIds={string.Join(",", _portalEntities.Keys.Select(k => $"0x{k:X4}"))}");
            return found;
        }

        private bool IsCheckpoint(ushort entityId, out ZoneCheckpoint checkpoint)
        {
            return _checkpointEntities.TryGetValue(entityId, out checkpoint);
        }

        private void HandlePortalActivation(RRConnection conn, ushort componentId, ushort targetEntityId, byte responseId, byte sessionId, ZonePortal portal)
        {
            Debug.LogError($"[PORTAL] Activating portal to {portal.TargetZone} @ {portal.SpawnPoint}");
            conn.SessionID = sessionId;
            conn.PendingPortalTransition = true;
            conn.PendingPortalTransitionReflected = false;
            conn.PendingPortalTransitionComponentId = componentId;
            conn.PendingPortalTransitionTargetEntityId = targetEntityId;
            conn.PendingPortalTransitionResponseId = responseId;
            conn.PendingPortalTransitionSessionId = sessionId;
            conn.PendingPortalTransitionTargetZone = portal.TargetZone ?? "";
            conn.PendingPortalTransitionSpawnPoint = portal.SpawnPoint ?? "";
            conn.PortalClientEntityEpochClosing = true;
            conn.PendingPortalTransitionResponseWriterSerial = 0;
            int purgedClientEntityMessages = conn.MessageQueue.Count;
            conn.MessageQueue.Clear();
            Debug.LogError($"[PORTAL-EPOCH] conn={conn.ConnId} component={componentId} purged={purgedClientEntityMessages} state=closing sourceFunction=ZoneClient::EnterLoading@0x005FC510->ClientEntityManager::~ClientEntityManager");
            QueuePortalActivationResponse(conn, componentId, targetEntityId, responseId, sessionId);

            if (portal.Name == "TownPortal")
            {
                SendDespawnEntity(conn, targetEntityId);
                _portalEntities.Remove(targetEntityId);
                ReleasePortalEntityId(targetEntityId);
                if (portal.TargetZone.Equals(conn.TownPortalZoneName, StringComparison.OrdinalIgnoreCase))
                {
                    conn.HasSavedTownPortal = false;
                    ClearTownPortalFromDB(conn);
                    Debug.LogError($"[PORTAL] Return portal used, cleared saved state");
                }
                Debug.LogError($"[PORTAL] Despawned town portal 0x{targetEntityId:X4}");
            }

            // Generated entry markers belong to the destination layout, available only during zone bootstrap.
            if (!string.IsNullOrEmpty(portal.SpawnPoint) && !DungeonMazeSpawner.IsProceduralZone(portal.TargetZone))
            {
                var waypoints = AuthoredGameplayCatalog.GetWaypointsForZone(portal.TargetZone);
                var waypoint = waypoints.FirstOrDefault(waypointData => waypointData.name.Equals(portal.SpawnPoint, StringComparison.OrdinalIgnoreCase));
                if (waypoint != null)
                {
                    conn.PendingSpawnFixedX = waypoint.PosFixedX;
                    conn.PendingSpawnFixedY = waypoint.PosFixedY;
                    conn.PendingSpawnFixedZ = waypoint.PosFixedZ;
                    Debug.LogError($"[PORTAL] Using waypoint '{portal.SpawnPoint}' fixed=({waypoint.PosFixedX}, {waypoint.PosFixedY}, {waypoint.PosFixedZ})");
                }
                else
                {
                    Debug.LogError($"[PORTAL]  Waypoint '{portal.SpawnPoint}' not found for zone '{portal.TargetZone}'");
                }
            }

            conn.ZonePortalSource = conn.CurrentZoneName;
            Debug.LogError($"[PORTAL] Transition scheduled after owner activation response target={portal.TargetZone} spawn={portal.SpawnPoint}");
        }

        private void SendMonsterLiveSnapshotToClient(RRConnection conn, Monster monster)
        {
            if (conn == null || monster == null || !conn.IsConnected || !conn.IsSpawned)
                return;
            if (!_monsterSpawnSentByConn.TryGetValue(conn.ConnId, out HashSet<uint> sentMonsters))
            {
                sentMonsters = new HashSet<uint>();
                _monsterSpawnSentByConn[conn.ConnId] = sentMonsters;
            }
            if (sentMonsters.Contains(monster.EntityId))
                return;

            if (!EnsureEncounterObject(conn, monster, true))
                return;
            if (!ResolveEntitySynchInfoForComponent(conn, (ushort)monster.BehaviorId, 0x04, EntitySynchInfoContext.EntityInitPrimer, monster.EntityId, "MON-LIVE-SNAPSHOT", out EntitySynchInfoDecision decision)
                || (decision.Flags & 0x02) == 0)
                decision = ResolveMonsterRuntimeHPDecision(monster, "MON-LIVE-SNAPSHOT", decision.Reason);

            MonsterLiveSnapshot snapshot = CaptureMonsterLiveSnapshot(conn, monster);
            ushort summonOwnerId = ResolveCombatSummonOwnerForViewer(conn, monster);
            if (monster.Summoner != null && summonOwnerId == 0)
                return;
            byte[] packet = CombatPackets.BuildMonsterLiveSnapshotPacket(
                monster,
                monster.BehaviorId,
                monster.SkillsId,
                monster.ManipulatorsId,
                monster.ModifiersId,
                snapshot,
                decision.ToResolved(monster.EntityId, monster.BehaviorId, 0x04, "MON-LIVE-SNAPSHOT"), summonOwnerId);
            if (!QueueClientEntityStream(conn, packet))
                return;

            sentMonsters.Add(monster.EntityId);
            if (!_monsterOwnerConnId.ContainsKey(monster.EntityId))
                _monsterOwnerConnId[monster.EntityId] = conn.ConnId;
            if (conn.Avatar != null)
                CombatRuntime.Instance.CommitMonsterClientVisibleSnapshotFixed(
                    monster,
                    (uint)conn.Avatar.Id,
                    snapshot.FixedX,
                    snapshot.FixedY,
                    snapshot.FixedZ,
                    snapshot.TargetFixedX,
                    snapshot.TargetFixedY,
                    snapshot.HeadingFixed,
                    snapshot.Moving);
            EntitySynchInfoAuthority.Instance.RecordMonsterOutboundHP(monster, decision.HPWire, "MON-LIVE-SNAPSHOT");
            Debug.LogError($"[MON-LIVE-SNAPSHOT] entity={monster.EntityId} conn={conn.ConnId} action={snapshot.ActionKind} pending={snapshot.PendingActionKind} spawn={snapshot.SpawnPhase}/{snapshot.SpawnCounter} generation={snapshot.ActionGeneration} fixed=({snapshot.FixedX},{snapshot.FixedY},{snapshot.FixedZ}) target=({snapshot.TargetFixedX},{snapshot.TargetFixedY}) moving={snapshot.Moving}");
        }

        private MonsterLiveSnapshot CaptureMonsterLiveSnapshot(RRConnection viewer, Monster monster)
        {
            uint viewerEntityId = viewer?.Avatar != null ? (uint)viewer.Avatar.Id : 0u;
            CombatRuntime.Instance.TryPeekMonsterClientVisibleMoverFixed(
                monster,
                viewerEntityId,
                out int fixedX,
                out int fixedY,
                out int fixedZ,
                out int targetFixedX,
                out int targetFixedY,
                out int headingFixed,
                out bool moving);

            WanderStateSnapshot wander = default;
            bool hasWander = !monster.AggroTriggered && WanderSimulator.Instance.TryGetSnapshot(monster.EntityId, out wander);
            RRConnection primaryOwner = FindConnectionByAvatarEntityId(monster.TargetId);
            ushort primaryTarget = ResolveRemoteAvatarEntityId(viewer, primaryOwner, monster.TargetId);
            RRConnection secondaryOwner = FindConnectionByAvatarEntityId(monster.AlertSourceEntityId);
            ushort secondaryTarget = ResolveRemoteAvatarEntityId(viewer, secondaryOwner, monster.AlertSourceEntityId);
            MonsterLiveActionKind actionKind = hasWander
                ? MonsterLiveActionKind.Wander
                : primaryTarget != 0 ? MonsterLiveActionKind.Follow : MonsterLiveActionKind.None;
            MonsterLiveActionKind pendingActionKind = MonsterLiveActionKind.None;

            DungeonRunners.Combat.Behavior.StateMachineSnapshot topStateMachine = null;
            ushort topCurrent = 5;
            ushort followCurrent = moving ? (ushort)2 : (ushort)5;
            DungeonRunners.Combat.Behavior.StateMachineSnapshot followStateMachine = null;
            int combatTimer = 0;
            byte actionGeneration = 0;
            byte spawnPhase = 100;
            byte spawnCounter = 0;
            if (monster.Behavior != null)
            {
                DungeonRunners.Combat.Behavior.MonsterBehavior2Snapshot behavior = monster.Behavior.GetSnapshot();
                topCurrent = (ushort)Math.Max(0, Math.Min(ushort.MaxValue, behavior.TopState));
                combatTimer = behavior.CombatTimer;
                actionGeneration = behavior.ActionGeneration;
                spawnPhase = behavior.SpawnPhase;
                spawnCounter = behavior.SpawnCounter;
                if (behavior.CurrentAction == DungeonRunners.Combat.Behavior.MonsterBehavior2.ActionSlot.Spawn)
                    actionKind = MonsterLiveActionKind.Spawn;
                else if (behavior.CurrentAction == DungeonRunners.Combat.Behavior.MonsterBehavior2.ActionSlot.Wander && hasWander)
                    actionKind = MonsterLiveActionKind.Wander;
                else if (behavior.CurrentAction == DungeonRunners.Combat.Behavior.MonsterBehavior2.ActionSlot.Follow)
                    actionKind = MonsterLiveActionKind.Follow;
                else if (behavior.CurrentAction == DungeonRunners.Combat.Behavior.MonsterBehavior2.ActionSlot.MoveTo)
                {
                    actionKind = MonsterLiveActionKind.MoveTo;
                    targetFixedX = monster.ReturnMoveTargetFixedX;
                    targetFixedY = monster.ReturnMoveTargetFixedY;
                }
                else if (behavior.CurrentAction == DungeonRunners.Combat.Behavior.MonsterBehavior2.ActionSlot.None)
                    actionKind = MonsterLiveActionKind.None;
                if (behavior.PendingAction == DungeonRunners.Combat.Behavior.MonsterBehavior2.ActionSlot.Wander)
                    pendingActionKind = MonsterLiveActionKind.Wander;
                else if (behavior.PendingAction == DungeonRunners.Combat.Behavior.MonsterBehavior2.ActionSlot.MoveTo)
                    pendingActionKind = MonsterLiveActionKind.MoveTo;
                topStateMachine = behavior.StateMachine;
                if (behavior.FollowActive)
                {
                    if (behavior.FollowState >= 0)
                        followCurrent = (ushort)Math.Min(ushort.MaxValue, behavior.FollowState);
                    followStateMachine = behavior.FollowStateMachine;
                }
            }

            return new MonsterLiveSnapshot(
                fixedX,
                fixedY,
                fixedZ,
                headingFixed,
                targetFixedX,
                targetFixedY,
                moving,
                monster.WorldEntityAnimationState,
                monster.WorldEntityAnimationId,
                monster.WorldEntityAnimationPlayTime,
                monster.WorldEntityAnimationSpeed,
                actionKind,
                pendingActionKind,
                spawnPhase,
                spawnCounter,
                wander,
                primaryTarget,
                primaryTarget,
                secondaryTarget,
                (ushort)Math.Max(0, Math.Min(ushort.MaxValue, combatTimer)),
                actionGeneration,
                0,
                topCurrent,
                topCurrent,
                topStateMachine,
                0xFFFF,
                followCurrent,
                followCurrent,
                followStateMachine);
        }

        private void QueuePortalActivationResponse(RRConnection conn, ushort componentId, ushort targetEntityId, byte responseId, byte sessionId)
        {
            // A closing room admits only its last portal response. Normal component traffic is already closed.
            if (conn.PortalClientEntityEpochClosing)
            {
                conn.MessageQueue.EnqueueDeferred(
                    () => BuildActivationResponse(conn, componentId, targetEntityId, responseId, sessionId, WritePlayerEntitySynch),
                    componentId: componentId);
            }
            else
                QueueTargetActionAck(conn, componentId, targetEntityId, responseId, sessionId, "PORTAL");

            Debug.LogError($"[PORTAL]  Queued portal activation response");
        }

        private void ProcessReflectedPortalTransitions()
        {
            foreach (RRConnection conn in GetConnectionInsertionOrderSnapshot())
            {
                if (!conn.IsConnected
                    || !conn.PendingPortalTransition
                    || !conn.PendingPortalTransitionReflected
                    || conn.PendingPortalTransitionResponseWriterSerial == 0
                    || unchecked((int)(_clientEntityUpdateSerial - conn.PendingPortalTransitionResponseWriterSerial)) <= 0)
                    continue;

                string targetZone = conn.PendingPortalTransitionTargetZone;
                string spawnPoint = conn.PendingPortalTransitionSpawnPoint;
                Debug.LogError($"[PORTAL] Transition executing after owner activation response target={targetZone} spawn={spawnPoint} responseSerial={conn.PendingPortalTransitionResponseWriterSerial} currentSerial={_clientEntityUpdateSerial}");
                ChangeZone(conn, targetZone, spawnPoint, queueEntityRemoval: true);
            }
        }

        private static void ClearPendingPortalTransition(RRConnection conn)
        {
            if (conn == null)
                return;
            conn.PendingPortalTransition = false;
            conn.PendingPortalTransitionReflected = false;
            conn.PendingPortalTransitionComponentId = 0;
            conn.PendingPortalTransitionTargetEntityId = 0;
            conn.PendingPortalTransitionResponseId = 0;
            conn.PendingPortalTransitionSessionId = 0;
            conn.PendingPortalTransitionTargetZone = "";
            conn.PendingPortalTransitionSpawnPoint = "";
            conn.PortalClientEntityEpochClosing = false;
            conn.PendingPortalTransitionResponseWriterSerial = 0;
        }

        private static void MarkPendingPortalTransitionResponseFlushed(RRConnection conn, IReadOnlyList<byte[]> messages, uint packetWriterTick, uint clientEntityUpdateSerial)
        {
            if (conn == null || !conn.PendingPortalTransition || conn.PendingPortalTransitionReflected || messages == null)
                return;
            ushort componentId = conn.PendingPortalTransitionComponentId;
            ushort targetEntityId = conn.PendingPortalTransitionTargetEntityId;
            byte responseId = conn.PendingPortalTransitionResponseId;
            byte sessionId = conn.PendingPortalTransitionSessionId;
            foreach (byte[] message in messages)
            {
                if (message == null || message.Length < 9)
                    continue;
                ushort candidateComponentId = (ushort)(message[1] | (message[2] << 8));
                ushort candidateTargetEntityId = (ushort)(message[7] | (message[8] << 8));
                if (message[0] != 0x35
                    || candidateComponentId != componentId
                    || message[3] != 0x01
                    || message[4] != responseId
                    || message[5] != 0x06
                    || message[6] != sessionId
                    || candidateTargetEntityId != targetEntityId)
                    continue;
                conn.PendingPortalTransitionReflected = true;
                conn.PendingPortalTransitionResponseWriterSerial = clientEntityUpdateSerial;
                Debug.LogError($"[PORTAL-FLUSH] conn={conn.ConnId} component={componentId} target={targetEntityId} response={responseId} session={sessionId} writerTick={packetWriterTick} serial={clientEntityUpdateSerial} state=sent");
                return;
            }
        }

        internal static bool TrySaveCheckpointActivation(RRConnection conn, string entityClass, string checkpointClass,
            Func<RRConnection, bool> save, out QuestProgressMutation progress, out bool unlocked)
        {
            // The travel destination can be unlocked before a quest asks to click its obelisk.
            var quests = QuestManager.Instance;
            string id = conn.ConnId.ToString();
            progress = quests.StageEntityActivation(conn, [entityClass]);
            unlocked = !string.IsNullOrEmpty(checkpointClass) && quests.UnlockCheckpoint(id, checkpointClass);
            if (!unlocked && progress.Updates.Count == 0)
                return true;

            bool saved = false;
            try
            {
                saved = save(conn);
                return saved;
            }
            finally
            {
                if (!saved)
                {
                    if (unlocked)
                        quests.GetPlayerState(id).UnlockedCheckpoints.Remove(checkpointClass);
                    quests.RollbackProgress(progress);
                }
            }
        }

        private void HandleCheckpointActivation(RRConnection conn, ushort componentId, ushort targetEntityId, byte responseId, byte sessionId, ZoneCheckpoint checkpoint, bool includeActivateResponse = true)
        {
            Debug.LogError($"[CHECKPOINT] Player activated checkpoint: {checkpoint.CheckpointGCType}");
            string cpClass = checkpoint.CheckpointGCType;
            bool known = AuthoredGameplayCatalog.Checkpoints.Any(c =>
                string.Equals(c.id, cpClass, StringComparison.OrdinalIgnoreCase));
            if (!TrySaveCheckpointActivation(conn, checkpoint.GCType, known ? cpClass : null,
                SavePlayerQuests, out var progress, out bool unlocked))
                return;
            try
            {
                conn.SessionID = sessionId;
                if (includeActivateResponse)
                {
                    if (!QueueTargetActionAck(conn, componentId, targetEntityId, responseId, sessionId, "CHECKPOINT"))
                        throw new InvalidOperationException("Checkpoint activation synchronization failed");
                }
                QuestManager.Instance.CommitProgress(conn, progress);
                Debug.LogError($"[CHECKPOINT] Queued activation response unlocked={unlocked} objectives={progress.Updates.Count}");
            }
            catch (Exception ex)
            {
                if (unlocked || progress.Updates.Count != 0)
                    QuarantineCommittedPersistenceSyncFailure(conn, "checkpoint-materialization", ex);
                else
                    Debug.LogError($"[CHECKPOINT] state=failed phase=materialization errorType={ex.GetType().Name} message='{ex.Message}'");
            }
        }

        private bool IsChest(ushort entityId, out ChestSpawnData chest)
        {
            return _chestEntities.TryGetValue(entityId, out chest);
        }

        private void HandleChestActivation(RRConnection conn, ushort componentId,
            ushort targetEntityId, byte responseId, byte sessionId, ChestSpawnData chest)
        {
            Debug.LogError($"[CHEST] ");
            Debug.LogError($"[CHEST] Opening: {chest.Label} gc={chest.GCType}");
            conn.SessionID = sessionId;

            QueueFacingActivation(conn, componentId, targetEntityId, responseId, sessionId,
                chest.PosFixedX, chest.PosFixedY, WritePlayerEntitySynch);

            QueueInteractiveActivation(conn, targetEntityId, chest.GCType);

            PlayerState playerState = GetPlayerState(conn.ConnId.ToString());
            int pLevel = playerState?.Level ?? 1;

            var drops = new List<LootDrop>();
            foreach (var (generator, count, slot) in chest.GetChestGenerators())
            {
                var slotDrops = GCObjectGeneratorTable.Instance.GenerateChestLoot(generator, count, pLevel, !IsPlayerFree(conn.LoginName), conn.AvatarGcType);
                drops.AddRange(slotDrops);
                Debug.LogError($"[CHEST] slot={slot} generator={generator} count={count} drops={slotDrops.Count} sourceFunction=NonCombatInteractiveDesc-ItemGenerator1-5");
            }

            UpgradePotionsForMembers(drops, conn);

            foreach (var drop in drops)
            {
                if (drop.IsGold)
                {
                    Debug.LogError($"[CHEST] +{drop.GoldAmount} gold");
                    if (drop.GoldAmount > 0)
                    {
                        bool goldCommitted = GiveGold(conn, (uint)drop.GoldAmount, $"nci-chest:{chest.GCType}");
                        if (QuestLootTracking)
                            Debug.LogError($"[QUEST-LOOT-TRACK] source=nci-chest-gold characterId={GetCharSqlId(conn)} entity={targetEntityId} gc='{chest.GCType}' quantity={drop.GoldAmount} dbCommit={goldCommitted} instance='{RoomRuntime.NormalizeInstanceKey(GetInstanceZoneKey(conn))}'");
                    }
                }
                else
                {
                    if (string.IsNullOrEmpty(drop.GCType)) { Debug.LogError("[CHEST]  Skipping null GCType"); continue; }
                    string _detectedChest = ResolveAuthoredItemClass(drop.GCType);

                    var item = new GCObject
                    {
                        GCClass = drop.GCType,
                        DFCClass = _detectedChest,
                        PresetScaleMod = drop.ScaleMod,
                        StoredRarity = (int)drop.Rarity,
                        StoredLevel = drop.ItemLevel,
                        HasGeneratedItemState = drop.HasGeneratedItemState,
                        RolledRequiresMembership = drop.RolledRequiresMembership,
                        GeneratedRequiresMembership = drop.RequiresMembership,
                        GeneratedItemModifiers = new List<string>(drop.ItemModifiers)
                    };

                    string itemOwner = $"nci-chest:{chest.Label}:{drop.GCType}";
                    var chestPlacement = ResolveItemDropPlacement(
                        conn,
                        conn.CurrentZoneName,
                        conn.InstanceId,
                        chest.PosFixedX,
                        chest.PosFixedY,
                        chest.PosFixedZ,
                        chest.HeadingFixed,
                        itemOwner);
                    if (!chestPlacement.Success)
                    {
                        Debug.LogError($"[CHEST] blocked item={drop.GCType} reason=missing-pathmap zone='{conn.CurrentZoneName}' instance={conn.InstanceId:X8}");
                        continue;
                    }

                    int itemHeadingFixed = ConsumeItemAddToWorldHeading(itemOwner);
                    ushort lootId = GetNextLootEntityId();
                    TrackDroppedItem(lootId, item, conn, 1, chestPlacement.FixedX, chestPlacement.FixedY, chestPlacement.FixedZ, pLevel, itemHeadingFixed);

                    SendDroppedItemSpawnPacket(conn, lootId, _droppedItems[lootId]);
                    Debug.LogError($"[CHEST]  {drop.Label} ({drop.Rarity}) at fixed ({chestPlacement.FixedX},{chestPlacement.FixedY},{chestPlacement.FixedZ})");
                }
            }

            _chestEntities.Remove(targetEntityId);

            Debug.LogError($"[CHEST] {chest.Label}: {drops.Count} drops, chest opened");
            Debug.LogError($"[CHEST] ");
        }

        private void HandleCheckpointUse(RRConnection conn, ushort componentId, byte responseId, byte sessionID, LEReader reader)
        {
            Debug.LogError($"[CHECKPOINT-USE] ");
            Debug.LogError($"[CHECKPOINT-USE] Player selected checkpoint destination!");

            try
            {
                string checkpointGcType = reader.ReadCString();
                Debug.LogError($"[CHECKPOINT-USE] Target checkpoint gcType: '{checkpointGcType}'");

                var checkpointData = AuthoredGameplayCatalog.GetCheckpointByGcType(checkpointGcType);

                if (checkpointData == null)
                {
                    Debug.LogError($"[CHECKPOINT-USE]  Checkpoint '{checkpointGcType}' not found in database!");
                    return;
                }

                string checkpointKey = checkpointData.gcType ?? checkpointGcType;
                if (checkpointKey.EndsWith("Entity", StringComparison.OrdinalIgnoreCase))
                    checkpointKey = checkpointKey.Substring(0, checkpointKey.Length - 6);
                PlayerQuestState questState = QuestManager.Instance.GetPlayerState(conn.ConnId.ToString());
                if (questState == null || !questState.UnlockedCheckpoints.Any(checkpoint =>
                    string.Equals(checkpoint, checkpointKey, StringComparison.OrdinalIgnoreCase)))
                {
                    Debug.LogError($"[CHECKPOINT-USE] checkpoint='{checkpointGcType}' state=rejected reason=locked");
                    return;
                }

                Debug.LogError($"[CHECKPOINT-USE] Found checkpoint: zone='{checkpointData.zone}', fixed=({checkpointData.PosFixedX}, {checkpointData.PosFixedY}, {checkpointData.PosFixedZ})");

                Action sendCheckpointUseResponse = () =>
                {
                    var checkpointUseMessage = new LEWriter();
                    checkpointUseMessage.WriteByte(0x35);
                    checkpointUseMessage.WriteUInt16(componentId);
                    checkpointUseMessage.WriteByte(0x01);
                    checkpointUseMessage.WriteByte(responseId);
                    checkpointUseMessage.WriteByte(0x52);
                    checkpointUseMessage.WriteByte(sessionID);
                    checkpointUseMessage.WriteByte(0x00);
                    if (!WritePlayerEntitySynch(conn, checkpointUseMessage))
                        throw new InvalidOperationException("checkpoint-use entity synch failed after durable transition commit");
                    SendToClient(conn, WrapClientEntityBody(checkpointUseMessage));
                };

                Debug.LogError($"[CHECKPOINT-USE]  Staged use response, teleporting to {checkpointData.zone}");

                ChangeZoneToPosition(
                    conn,
                    checkpointData.zone,
                    checkpointData.PosFixedX,
                    checkpointData.PosFixedY,
                    checkpointData.PosFixedZ,
                    sendCheckpointUseResponse);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[CHECKPOINT-USE] state=failed message='{ex.Message}' stack='{ex.StackTrace}'");
            }
        }

        private void SendActivationResponse(RRConnection conn, ushort componentId, ushort targetEntityId, byte responseId, byte sessionId)
        {
            var writer = new LEWriter();
            writer.WriteByte(0x07);
            writer.WriteByte(0x35);
            writer.WriteUInt16(componentId);
            writer.WriteByte(0x2E);

            writer.WriteByte(0x02);
            writer.WriteByte(0x06);
            writer.WriteByte(responseId);
            writer.WriteByte(sessionId);

            writer.WriteUInt16(targetEntityId);

            writer.WriteByte(0x06);

            SendCompressedA(conn, 0x01, 0x0f, writer.ToArray());
            Debug.LogError($"[ACTIVATE] Sent activation response");
        }

        internal static bool QueueTownPortalUpdates(RRConnection conn, ushort inventoryId, uint itemSlot,
            byte[] remainingItem, Func<RRConnection, LEWriter, bool> writeSynch)
        {
            // Freeze the committed item and destination now, then sample HP in the outgoing frame.
            ushort questsId = conn.QuestManagerId;
            uint zoneId = conn.CurrentZoneId;
            string zoneName = conn.CurrentZoneName;
            return QueueSimulationComponentUpdate(conn, inventoryId, () =>
            {
                var writer = new LEWriter();
                writer.WriteByte(0x35);
                writer.WriteUInt16(inventoryId);
                writer.WriteByte(0x1F);
                writer.WriteUInt32(itemSlot);
                if (!writeSynch(conn, writer))
                    throw new InvalidOperationException("Town portal item removal synchronization failed");
                if (remainingItem != null)
                {
                    writer.WriteByte(0x35);
                    writer.WriteUInt16(inventoryId);
                    writer.WriteByte(0x1E);
                    writer.WriteByte(0x0B);
                    writer.WriteBytes(remainingItem);
                    if (!writeSynch(conn, writer))
                        throw new InvalidOperationException("Town portal stack synchronization failed");
                }
                writer.WriteBytes(BuildWaypointDestination(conn, questsId, zoneId, zoneName, writeSynch));
                return writer.ToArray();
            });
        }

        private static byte[] BuildWaypointDestination(RRConnection conn, ushort questsId, uint zoneId,
            string zoneName, Func<RRConnection, LEWriter, bool> writeSynch)
        {
            // QuestManager belongs to Player, not to the avatar that owns the inventory.
            var destination = new LEWriter();
            destination.WriteByte(0x35);
            destination.WriteUInt16(questsId);
            destination.WriteByte(0x0A);
            destination.WriteByte(string.IsNullOrEmpty(zoneName) ? (byte)0 : (byte)1);
            destination.WriteUInt32(zoneId);
            destination.WriteCString(zoneName);
            destination.WriteCString("");
            if (!writeSynch(conn, destination))
                throw new InvalidOperationException("Town portal quest-manager synchronization failed");
            return destination.ToArray();
        }

        internal static bool TryPlaceTownPortal(PathMap map, int x, int y, int headingFixed, out int fx, out int fy)
        {
            int degrees = ((headingFixed + 0x80) >> 8) % 360;
            if (degrees < 0) degrees += 360;
            int dx = UnitMover.ZRotateSinFixed(degrees);
            int dy = UnitMover.ZRotateCosFixed(degrees);
            fx = x;
            fy = y;
            // Keep the entire offset on the player's side of a wall.
            if (map != null && !map.IsWalkableFixed(x, y))
                return false;
            for (int step = 1; step <= 10; step++)
            {
                int nextX = x + dx * step;
                int nextY = y + dy * step;
                if (map != null && !map.IsWalkableFixed(nextX, nextY))
                    break;
                fx = nextX;
                fy = nextY;
            }
            return true;
        }

        public bool SpawnTownPortalWithRemoval(RRConnection conn, string targetZone,
      ushort componentId, uint itemSlotId, PlayerState playerState,
      GCObject item, string gcLower, byte itemX, byte itemY, int remainingCount)
        {
            if (!TryAllocatePortalEntityId(out ushort portalEntityId))
            {
                Debug.LogError($"[TOWN-PORTAL] state=blocked reason=entity-id-exhausted range=0x{PORTAL_ID_MIN:X4}-0x{PORTAL_ID_MAX:X4}");
                return false;
            }

            PathMap map = PathMapCatalog.Instance.GetPathMap(GetInstanceZoneKey(conn));
            if (!TryPlaceTownPortal(map, conn.PlayerPosFixedX, conn.PlayerPosFixedY,
                    conn.PlayerHeadingFixed, out int fx, out int fy))
            {
                ReleasePortalEntityId(portalEntityId);
                return false;
            }
            int fz = conn.PlayerPosFixedZ;
            Debug.LogError($"[TOWN-PORTAL] Player fixed=({conn.PlayerPosFixedX},{conn.PlayerPosFixedY}) headingFixed={conn.PlayerHeadingFixed} portalFixed=({fx},{fy})");

            _portalEntities[portalEntityId] = new ZonePortal
            {
                Id = portalEntityId,
                GCType = "items.townportal.TownPortalBlue",
                Name = "TownPortal",
                PosFixedX = fx,
                PosFixedY = fy,
                PosFixedZ = fz,
                TargetZone = targetZone,
                SpawnPoint = "",
                Width = 3,
                Height = 3,
                Color = 0x0000FFFF
            };

            conn.HasSavedTownPortal = true;
            conn.TownPortalZoneName = conn.CurrentZoneName;
            conn.TownPortalInstanceId = GroupDirectory.Instance.GetGroupForConn(conn.ConnId) == null ? conn.InstanceId : 0;
            conn.TownPortalZoneId = conn.CurrentZoneId;
            conn.TownPortalTargetZone = targetZone;
            conn.TownPortalPosFixedX = fx;
            conn.TownPortalPosFixedY = fy;
            conn.TownPortalPosFixedZ = fz;

            if (!_selectedCharacter.ContainsKey(conn.LoginName))
            {
                _portalEntities.Remove(portalEntityId);
                ReleasePortalEntityId(portalEntityId);
                ClearTownPortalCreationState(conn);
                return false;
            }
            if (_selectedCharacter.ContainsKey(conn.LoginName))
            {
                var saveChar = GetActiveCharacter(conn)?.DeepClone();
                if (saveChar == null)
                {
                    _portalEntities.Remove(portalEntityId);
                    ReleasePortalEntityId(portalEntityId);
                    ClearTownPortalCreationState(conn);
                    return false;
                }
                if (saveChar != null)
                {
                    saveChar.tpZone = conn.TownPortalZoneName;
                    saveChar.tpZoneId = unchecked((int)conn.TownPortalZoneId);
                    saveChar.tpTargetZone = conn.TownPortalTargetZone;
                    saveChar.tpPosFixedX = conn.TownPortalPosFixedX;
                    saveChar.tpPosFixedY = conn.TownPortalPosFixedY;
                    saveChar.tpPosFixedZ = conn.TownPortalPosFixedZ;
                    if (!TrySaveCharacterForConn(conn, saveChar, "town-portal-create"))
                    {
                        _portalEntities.Remove(portalEntityId);
                        ReleasePortalEntityId(portalEntityId);
                        ClearTownPortalCreationState(conn);
                        return false;
                    }
                    Debug.LogError("[TOWN-PORTAL] Saved to DB");
                }
            }

            try
            {
            byte[] remainingItem = null;
            if (remainingCount > 0)
            {
                var itemWriter = new LEWriter();
                int remainingLevel = item.StoredLevel >= 0 ? item.StoredLevel : Math.Max(1, item.GetItemRequiredLevel());
                item.WriteItemData(itemWriter, itemSlotId, itemX, itemY, (byte)Math.Min(remainingCount, byte.MaxValue), remainingLevel);
                remainingItem = itemWriter.ToArray();
            }

            if (!QueueTownPortalUpdates(conn, componentId, itemSlotId, remainingItem, WritePlayerEntitySynch))
                throw new InvalidOperationException("Town portal updates could not be queued");

            var spawnWriter = new LEWriter();
            spawnWriter.WriteByte(0x07);
            spawnWriter.WriteByte(0x01);
            spawnWriter.WriteUInt16(portalEntityId);
            spawnWriter.WriteByte(0xFF);
            spawnWriter.WriteCString("items.townportal.TownPortalBlue");

            spawnWriter.WriteByte(0x02);
            spawnWriter.WriteUInt16(portalEntityId);
            spawnWriter.WriteUInt32(0x06);
            spawnWriter.WriteInt32(fx);
            spawnWriter.WriteInt32(fy);
            spawnWriter.WriteInt32(fz);
            spawnWriter.WriteInt32(0);
            spawnWriter.WriteByte(0x01);
            spawnWriter.WriteUInt16((ushort)(conn.Avatar?.Id ?? 0));

            spawnWriter.WriteCString(targetZone);
            spawnWriter.WriteCString("");
            spawnWriter.WriteByte(0x02);
            spawnWriter.WriteUInt32(0x00);
            spawnWriter.WriteUInt32(conn.CurrentZoneId);

            spawnWriter.WriteByte(0x06);

            Debug.LogError($"[TOWN-PORTAL] Spawning TownPortalBlue 0x{portalEntityId:X4} at fixed ({fx},{fy}) {targetZone} zoneGUID={conn.CurrentZoneId}");
            Debug.LogError($"[TOWN-PORTAL] Saved portal: zone={conn.TownPortalZoneName} posFixed=({fx},{fy})");
            SendCompressedA(conn, 0x01, 0x0f, spawnWriter.ToArray());

            var otherWriter = new LEWriter();
            otherWriter.WriteByte(0x07);
            otherWriter.WriteByte(0x01);
            otherWriter.WriteUInt16(portalEntityId);
            otherWriter.WriteByte(0xFF);
            otherWriter.WriteCString("items.townportal.TownPortalBlue");
            otherWriter.WriteByte(0x02);
            otherWriter.WriteUInt16(portalEntityId);
            otherWriter.WriteUInt32(0x04);
            otherWriter.WriteInt32(fx);
            otherWriter.WriteInt32(fy);
            otherWriter.WriteInt32(fz);
            otherWriter.WriteInt32(0);
            otherWriter.WriteByte(0x01);
            otherWriter.WriteUInt16((ushort)(conn.Avatar?.Id ?? 0));
            otherWriter.WriteCString(targetZone);
            otherWriter.WriteCString("");
            otherWriter.WriteByte(0x02);
            otherWriter.WriteUInt32(0x00);
            otherWriter.WriteUInt32(conn.CurrentZoneId);
            otherWriter.WriteByte(0x06);

            byte[] otherPortalPacket = otherWriter.ToArray();
            foreach (var other in GetConnectionInsertionOrderSnapshot())
            {
                if (other == conn) continue;
                if (!other.IsSpawned) continue;
                if (other.CurrentZoneGcType != conn.CurrentZoneGcType) continue;
                if (other.InstanceId != conn.InstanceId) continue;
                SendCompressedA(other, 0x01, 0x0f, otherPortalPacket);
            }
            Debug.LogError($"[TOWN-PORTAL] Broadcast portal to other players in zone");
            return true;
            }
            catch (Exception ex)
            {
                QuarantineCommittedPersistenceSyncFailure(conn, "town-portal-materialization", ex);
                return true;
            }
        }

        private static void ClearTownPortalCreationState(RRConnection conn)
        {
            if (conn == null)
                return;
            conn.HasSavedTownPortal = false;
            conn.TownPortalZoneName = "";
            conn.TownPortalInstanceId = 0;
            conn.TownPortalZoneId = 0;
            conn.TownPortalTargetZone = "";
            conn.TownPortalPosFixedX = 0;
            conn.TownPortalPosFixedY = 0;
            conn.TownPortalPosFixedZ = 0;
        }

        private void SpawnReturnTownPortal(RRConnection conn)
        {
            if (!conn.HasSavedTownPortal) return;
            if (!conn.CurrentZoneName.Equals(conn.TownPortalZoneName, StringComparison.OrdinalIgnoreCase)) return;

            if (!TryAllocatePortalEntityId(out ushort portalEntityId))
            {
                Debug.LogError($"[TOWN-PORTAL] state=blocked reason=return-entity-id-exhausted range=0x{PORTAL_ID_MIN:X4}-0x{PORTAL_ID_MAX:X4}");
                return;
            }
            var spawnWriter = new LEWriter();
            spawnWriter.WriteByte(0x07);
            ClientEntityRootRecord.WriteSnapshot(spawnWriter, new[] { BuildReturnTownPortalRootRecord(portalEntityId, conn) });
            spawnWriter.WriteByte(0x06);

            SendCompressedA(conn, 0x01, 0x0f, spawnWriter.ToArray());
            conn.HasSavedTownPortal = false;
            ClearTownPortalFromDB(conn);
            Debug.LogError($"[TOWN-PORTAL] Re-spawned return portal at fixed ({conn.TownPortalPosFixedX},{conn.TownPortalPosFixedY})");

            byte[] returnPortalPacket = spawnWriter.ToArray();
            foreach (var other in GetConnectionInsertionOrderSnapshot())
            {
                if (other == conn) continue;
                if (!other.IsSpawned) continue;
                if (other.CurrentZoneGcType != conn.CurrentZoneGcType) continue;
                if (other.InstanceId != conn.InstanceId) continue;
                SendCompressedA(other, 0x01, 0x0f, returnPortalPacket);
            }

            _pendingReturnTownPortalDespawns.Add((
                portalEntityId,
                conn.CurrentZoneGcType,
                conn.InstanceId,
                checked(_combatTick + RETURN_TOWN_PORTAL_LIFETIME_TICKS)));
        }

        private void ProcessPendingReturnTownPortalDespawns(uint tickIndex)
        {
            for (int pendingIndex = 0; pendingIndex < _pendingReturnTownPortalDespawns.Count;)
            {
                var pending = _pendingReturnTownPortalDespawns[pendingIndex];
                if (!HasReachedSimulationTick(tickIndex, pending.DueTick))
                {
                    pendingIndex++;
                    continue;
                }

                int queued = 0;
                foreach (RRConnection recipient in GetConnectionInsertionOrderSnapshot())
                {
                    if (recipient == null || !recipient.IsConnected || !recipient.IsSpawned) continue;
                    if (!string.Equals(recipient.CurrentZoneGcType, pending.ZoneGcType, StringComparison.Ordinal)) continue;
                    if (recipient.InstanceId != pending.InstanceId) continue;
                    var writer = new LEWriter();
                    writer.WriteByte(0x07);
                    writer.WriteByte(0x05);
                    writer.WriteUInt16(pending.EntityId);
                    writer.WriteByte(0x06);
                    if (QueueClientEntityStream(recipient, writer.ToArray()))
                        queued++;
                }

                _pendingReturnTownPortalDespawns.RemoveAt(pendingIndex);
                ReleasePortalEntityId(pending.EntityId);
                Debug.LogError($"[TOWN-PORTAL] Queued return portal despawn entity=0x{pending.EntityId:X4} tick={tickIndex} recipients={queued}");
            }
        }

        private bool ClearTownPortalFromDB(RRConnection conn)
        {
            if (conn.LoginName == null || !_selectedCharacter.ContainsKey(conn.LoginName)) return false;
            var ch = GetActiveCharacter(conn)?.DeepClone();
            if (ch == null) return false;
            ch.tpZone = "";
            ch.tpZoneId = 0;
            ch.tpTargetZone = "";
            ch.tpPosFixedX = 0;
            ch.tpPosFixedY = 0;
            ch.tpPosFixedZ = 0;
            if (!TrySaveCharacterForConn(conn, ch, "town-portal-clear")) return false;
            Debug.LogError("[TOWN-PORTAL] Cleared from DB");
            return true;
        }


        [System.Serializable]
        public class ZoneNPC
        {
            public uint Id;
            public uint UnitBehaviorId;
            public bool IsInteractiveObject;
            public string GCClass;
            public string Name;
            public int PosFixedX;
            public int PosFixedY;
            public int PosFixedZ;
            public int HeadingFixed;
            public bool HasFixedPosition;
            public uint HitPointsWire;
            public bool IsMerchant;
            public uint MerchantId;
            public bool IsAdminMerchant;
            public bool IsTrainer;
            public uint TrainerId;
            public bool IsBank;
            public uint BankComponentId;
            public bool IsPosseMagnate;
            public uint PosseOptionComponentId;
            public List<string> TrainerSkills;
        }

        private static List<string> GetTrainerSkillList(string npcGcClass)
        {
            if (npcGcClass.IndexOf("TrainerFighter", System.StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return new List<string>
                {
                    "skills.generic.1HMeleeSpeedBuff",
                    "skills.generic.2HMeleeSpeedBuff",
                    "skills.generic.CleaveUpgradeProcPassive",
                    "skills.generic.FearResistModPassive",
                    "skills.generic.Butcher",
                    "skills.generic.Cleave",
                    "skills.generic.ShadowRage",
                    "skills.generic.DivineDamageBuff",
                    "skills.generic.DivineResistBuff",
                    "skills.generic.DivineResistPassive",
                    "skills.generic.FearMeleeAttack",
                    "skills.generic.FighterClassPassive",
                    "skills.generic.HealSelf",
                    "skills.generic.Charge",
                    "skills.generic.BlockKnockdownProcPassive",
                    "skills.generic.MinMoveSpeedBuff",
                    "skills.generic.MeleeAttackRatingModPassive",
                    "skills.generic.FireMeleeSummon",
                    "skills.generic.AggroIncreaseModBuff",
                    "skills.generic.MeleeDamageReflectionBuff",
                    "skills.generic.Stomp",
                    "skills.generic.DivineMeleeAttack",
                    "skills.generic.StunResistBuff",
                    "skills.generic.SlowDeBuff",
                    "skills.generic.MeleeAttackSpeedModPassive",
                };
            }
            else if (npcGcClass.IndexOf("TrainerMage", System.StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return new List<string>
                {
                    "skills.generic.ManaShield",
                    "skills.generic.MageClassPassive",
                    "skills.Generic.SummonSnowman",
                    "skills.generic.IceDamageBuff",
                    "skills.generic.IceTargetedBurst",
                    "skills.generic.SummonerClassPassive",
                    "skills.generic.FireCone",
                    "skills.generic.ShadowDamageBuff",
                    "skills.generic.FireBolt",
                    "skills.generic.FireResistBuff",
                    "skills.generic.FireResistPassive",
                    "skills.generic.DivineIntervention",
                    "skills.generic.IceBolt",
                    "skills.generic.IceResistBuff",
                    "skills.generic.IceMultiBolt",
                    "skills.generic.IceResistPassive",
                    "skills.generic.ShadowLightningUpgradeProcPassive",
                    "skills.generic.MagicDamageModPassive",
                    "skills.generic.SnowManIceDamageProcAuraModBuff",
                    "skills.generic.IceTargetedBurstUpgradeProcPassive",
                    "skills.generic.SnowmanFreezeAura",
                    "skills.generic.FireDamageBuff",
                    "skills.generic.DivineRay",
                    "skills.generic.FireRing",
                    "skills.generic.ShadowBolt",
                    "skills.generic.ShadowLightning",
                    "skills.generic.ShadowResistBuff",
                    "skills.generic.ShadowResistPassive",
                    "skills.generic.ShadowLightningKnockdown",
                    "skills.generic.ShadowTendrils",
                    "skills.generic.SnowmanHealthModAuraBuff",
                    "skills.generic.ManaSelf",
                    "skills.generic.Teleport",
                };
            }
            else if (npcGcClass.IndexOf("TrainerRanger", System.StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return new List<string>
                {
                    "skills.generic.Blight",
                    "skills.generic.InfectiousPoisonUpgradeProcPassive",
                    "skills.generic.RangerClassPassive",
                    "skills.generic.FireCurseShot",
                    "skills.generic.MonsterBaitHealthModPassive",
                    "skills.generic.FireShot",
                    "skills.generic.FearShot",
                    "skills.generic.PoisonBlastRadius",
                    "skills.generic.PoisonDamageBuff",
                    "skills.generic.SummonMonsterBait",
                    "skills.generic.PoisonTrail",
                    "skills.generic.NoxiousShot",
                    "skills.generic.PoisonResistBuff",
                    "skills.generic.PoisonResistPassive",
                    "skills.generic.PoisonShot",
                    "skills.generic.PenetrateKnockdownShot",
                    "skills.generic.RangedSpeedBuff",
                    "skills.generic.IceShot",
                    "skills.generic.Sprint",
                    "skills.generic.RangeAttackSpeedModPassive",
                };
            }
            return new List<string>();
        }


        private void InitializeTownNPCs()
        {
            Debug.LogError("");
            Debug.LogError("[INIT-TOWN-NPCS] phase=start zone=town");
            Debug.LogError("");

            var townZone = _zoneOrder.FirstOrDefault(z => z.name.ToLower() == "town");
            if (townZone == null)
            {
                Debug.LogError("[INIT-TOWN-NPCS] zone=town state=missing");
                return;
            }

            uint zoneId = townZone.id;
            _zoneNPCs[zoneId] = new List<ZoneNPC>();

            if (AuthoredGameplayCatalog.TownNPCs == null || AuthoredGameplayCatalog.TownNPCs.Count == 0)
            {
                Debug.LogError("[INIT-TOWN-NPCS] zone=town state=empty");
                return;
            }

            foreach (var npcData in AuthoredGameplayCatalog.TownNPCs)
            {
                var npc = CreateZoneNpc(npcData);

                _zoneNPCs[zoneId].Add(npc);
                string tags = (npc.IsMerchant ? " merchant=true" : "") + (npc.IsTrainer ? $" trainerId={npc.TrainerId}" : "") + (npc.IsBank ? $" bankId={npc.BankComponentId}" : "") + (npc.IsPosseMagnate ? $" posseId={npc.PosseOptionComponentId}" : "");
                Debug.LogError($"[INIT-TOWN-NPCS] create name='{npc.Name}' id={npc.Id}{tags}");
            }
            var tutorialZone = _zoneOrder.FirstOrDefault(z => z.name.ToLower() == "tutorial");
            if (tutorialZone != null)
            {
                uint tutorialZoneId = tutorialZone.id;
                _zoneNPCs[tutorialZoneId] = new List<ZoneNPC>();

                if (AuthoredGameplayCatalog.TutorialNPCs != null && AuthoredGameplayCatalog.TutorialNPCs.Count > 0)
                {
                    foreach (var npcData in AuthoredGameplayCatalog.TutorialNPCs)
                    {
                        var npc = CreateZoneNpc(npcData);

                        _zoneNPCs[tutorialZoneId].Add(npc);
                        string tags = (npc.IsMerchant ? " merchant=true" : "") + (npc.IsTrainer ? $" trainerId={npc.TrainerId}" : "") + (npc.IsBank ? $" bankId={npc.BankComponentId}" : "") + (npc.IsPosseMagnate ? $" posseId={npc.PosseOptionComponentId}" : "");
                        Debug.LogError($"[INIT-TUTORIAL-NPCS] create name='{npc.Name}' id={npc.Id}{tags}");
                    }
                }


                Debug.LogError($"[INIT-TOWN-NPCS] zone=town count={_zoneNPCs[zoneId].Count}");
                Debug.LogError("");
            }

            var pvpZone = _zoneOrder.FirstOrDefault(z => z.name.Equals("pvp_start", StringComparison.OrdinalIgnoreCase));
            if (pvpZone != null && AuthoredGameplayCatalog.PvpNPCs != null && AuthoredGameplayCatalog.PvpNPCs.Count > 0)
            {
                uint pvpZoneId = pvpZone.id;
                _zoneNPCs[pvpZoneId] = new List<ZoneNPC>();

                foreach (var npcData in AuthoredGameplayCatalog.PvpNPCs)
                {
                    bool isPvpNpc = npcData.gcType.IndexOf("L33tenant", StringComparison.OrdinalIgnoreCase) >= 0
                                 || npcData.name.IndexOf("L33tenant", StringComparison.OrdinalIgnoreCase) >= 0;
                    var npc = CreateZoneNpc(npcData);

                    _zoneNPCs[pvpZoneId].Add(npc);
                    Debug.LogError($"[INIT-PVP-NPCS] create name='{npc.Name}' id={npc.Id} pvpQueue={isPvpNpc}");
                }
                Debug.LogError($"[INIT-PVP-NPCS] zone=pvp_start count={_zoneNPCs[pvpZoneId].Count}");
            }
            InitializeAuthoredZoneNPCs();
        }

        private ZoneNPC CreateZoneNpc(NPCData npcData, bool? merchant = null, List<ushort> reservations = null)
        {
            bool isMerchant = merchant ?? MerchantRuntime.IsMerchant(npcData.gcType);
            bool isTrainer = npcData.gcType.IndexOf("Trainer", StringComparison.OrdinalIgnoreCase) >= 0;
            bool isBank = npcData.gcType.EndsWith(".Bank", StringComparison.OrdinalIgnoreCase);
            bool isPosseMagnate = npcData.gcType.EndsWith(".PosseMagnate", StringComparison.OrdinalIgnoreCase);
            return new ZoneNPC
            {
                GCClass = npcData.gcType,
                IsInteractiveObject = NativeAuthoredClasses.IsDerivedFrom(
                    GCDatabase.Instance.ResolveWithInheritance(npcData.gcType)?.NativeClassName, "NonCombatInteractive"),
                Name = npcData.name,
                PosFixedX = npcData.PosFixedX,
                PosFixedY = npcData.PosFixedY,
                PosFixedZ = npcData.PosFixedZ,
                HeadingFixed = npcData.HeadingFixed,
                HasFixedPosition = true,
                Id = AllocateGeneralEntityId(reservations),
                UnitBehaviorId = AllocateGeneralEntityId(reservations),
                IsMerchant = isMerchant,
                MerchantId = isMerchant ? AllocateGeneralEntityId(reservations) : 0,
                IsTrainer = isTrainer,
                TrainerId = isTrainer ? AllocateGeneralEntityId(reservations) : 0,
                TrainerSkills = isTrainer ? GetTrainerSkillList(npcData.gcType) : null,
                IsBank = isBank,
                BankComponentId = isBank ? AllocateGeneralEntityId(reservations) : 0,
                IsPosseMagnate = isPosseMagnate,
                PosseOptionComponentId = isPosseMagnate ? AllocateGeneralEntityId(reservations) : 0
            };
        }

        private void InitializeAuthoredZoneNPCs()
        {
            foreach (Zone zone in _zoneOrder)
            {
                if (_zoneNPCs.ContainsKey(zone.id)
                    || !AuthoredGameplayCatalog.NPCsByZone.TryGetValue(zone.name, out List<NPCData> definitions))
                    continue;
                var npcs = new List<ZoneNPC>();
                foreach (NPCData definition in definitions)
                {
                    bool merchant = AuthoredGameplayCatalog.Merchants.Any(entry => string.Equals(entry.npcGcType, definition.gcType, StringComparison.OrdinalIgnoreCase));
                    npcs.Add(CreateZoneNpc(definition, merchant));
                }
                _zoneNPCs.Add(zone.id, npcs);
            }
        }

        private void SendZoneNPCs(RRConnection conn, uint zoneId)
        {
            if (!TryGetZoneNpcsForConnection(conn, out var npcs) || npcs.Count == 0)
            {
                Debug.LogError($"[SEND-ZONE-NPCS] zone={zoneId} state=empty");
                return;
            }
            var roots = new List<ClientEntityRootRecord>(npcs.Count);
            foreach (ZoneNPC npc in npcs)
            {
                // Some quest givers are objects. Preserve their NPC identity for
                // quest routing but use the component layout of their actual class.
                if (npc.IsInteractiveObject)
                {
                    roots.Add(WorldEntitySpawner.BuildEntityRootRecord((ushort)npc.Id, (ushort)npc.UnitBehaviorId,
                        new WorldEntityData
                        {
                            GCType = npc.GCClass,
                            EntityType = "npc",
                            Flags = 0x06,
                            PosFixedX = npc.PosFixedX,
                            PosFixedY = npc.PosFixedY,
                            PosFixedZ = npc.PosFixedZ,
                            HeadingFixed = npc.HeadingFixed
                        }));
                    continue;
                }

                ushort skillsId = (ushort)AllocateZoneEntityId(conn);
                ushort manipulatorsId = (ushort)AllocateZoneEntityId(conn);
                ushort modifiersId = (ushort)AllocateZoneEntityId(conn);
                uint npcHPWire = ResolveNpcMaxHealthWire(npc.GCClass);
                ClientEntityRootRecord root = BuildNpcRootRecord(npc, skillsId, manipulatorsId, modifiersId);
                var pvpAccess = GetPvpAccessPoint(npc.GCClass);
                if (pvpAccess != null)
                {
                    ClientEntityRootRecord.Component access = root.AddComponent((ushort)AllocateZoneEntityId(conn), false);
                    WriteGCType(access.Type, pvpAccess.Value.subPath, preserveCase: true);
                }
                roots.Add(root);
                npc.HitPointsWire = npcHPWire;
            }
            var writer = new LEWriter();
            writer.WriteByte(0x07);
            ClientEntityRootRecord.WriteSnapshot(writer, roots);
            foreach (ZoneNPC npc in npcs)
            {
                if (!npc.IsInteractiveObject)
                {
                    WriteNpcPlacementUpdate(writer, npc, npc.HitPointsWire);
                    if (ServerDiagnostics.IsEnabled("desyncForensicsTracking"))
                        Debug.LogError($"[NPC-PLACEMENT] entity={npc.Id} type={npc.GCClass} behavior={npc.UnitBehaviorId} level={NpcPlacementLevel} hp={npc.HitPointsWire}");
                }
            }
            writer.WriteByte(0x06);
            byte[] packetData = writer.ToArray();
            SendCompressedA(conn, 0x01, 0x0f, packetData);
            MarkSimulationParityNpcsKnown(conn, zoneId, npcs);
            if (VerbosePacketLogging) Debug.LogError($"[SEND-ZONE-NPCS] sent={npcs.Count} bytes={packetData.Length}");
        }

        private readonly Dictionary<string, (string subPath, string matchType)?> _pvpAccessPointCache =
            new Dictionary<string, (string subPath, string matchType)?>(StringComparer.OrdinalIgnoreCase);

        private sealed class PendingGroupGotoWarpInput
        {
            public ulong Sequence;
            public uint AvatarId;
            public uint Lifecycle;
            public string InstanceKey;
            public ushort ComponentId;
            public uint TargetCharSqlId;
            public string TargetLogin;
            public int FixedX;
            public int FixedY;
            public int FixedZ;
        }

        private readonly ConditionalWeakTable<byte[], PendingGroupGotoWarpInput> _groupGotoWarpMessages = new();
        private ulong _nextGroupGotoWarpSequence;

        private (string subPath, string matchType)? GetPvpAccessPoint(string gcType)
        {
            if (string.IsNullOrEmpty(gcType)) return null;
            if (_pvpAccessPointCache.TryGetValue(gcType, out var cached)) return cached;

            (string subPath, string matchType)? result = null;
            try
            {
                var node = GCDatabase.Instance?.ResolveWithInheritance(gcType);
                if (node != null)
                {
                    foreach (var child in node.EnumerateChildrenInOrder())
                    {
                        if (child != null && !string.IsNullOrEmpty(child.Extends)
                            && child.Extends.IndexOf("PVPAccessPoint", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            result = (gcType + "." + child.Name, child.GetString("MatchType"));
                            break;
                        }
                    }
                }
            }
            catch (Exception ex) { Debug.LogError($"[PVP-ACCESS] resolve failed for '{gcType}': {ex.Message}"); }

            _pvpAccessPointCache[gcType] = result;
            return result;
        }

        private bool QueueGroupGotoWarp(RRConnection source, RRConnection target, uint targetCharSqlId, int fixedX, int fixedY, int fixedZ)
        {
            if (source == null
                || target == null
                || !source.IsConnected
                || !target.IsConnected
                || !source.IsSpawned
                || !target.IsSpawned
                || !source.TickUpdatesActive
                || !target.TickUpdatesActive
                || !source.AllowFlush
                || !target.AllowFlush
                || !IsSameMovementRuntime(source, target))
                return false;

            ushort componentId = ResolveClientControlComponentId(source, 0);
            if (componentId == 0)
                return false;

            var peerWarps = new List<(RRConnection Viewer, ushort BehaviorId, RemotePeerActionState State)>();
            foreach (RRConnection viewer in GetConnectionInsertionOrderSnapshot())
            {
                if (viewer == null || viewer == source || !viewer.IsConnected || !viewer.IsSpawned || !viewer.AllowFlush)
                    continue;
                if (!IsSameMovementRuntime(viewer, source))
                    continue;
                if (!TryResolveRemoteBehaviorForViewer(viewer, source, out ushort remoteBehaviorId))
                    continue;
                RemotePeerActionState state = GetRemotePeerActionState(viewer, source, false);
                if (state == null)
                    return false;
                peerWarps.Add((viewer, remoteBehaviorId, state));
            }

            bool removeZoneSpawnInvulnerability = IsZoneSpawnInvulnerabilityActive(source);
            ushort remoteModifiersId = source.ReplicaModId;
            if (removeZoneSpawnInvulnerability && peerWarps.Count != 0 && remoteModifiersId == 0)
                return false;

            string instanceKey = RoomRuntime.NormalizeInstanceKey(ResolveConnectionInstanceKey(source));
            ulong sequence = ++_nextGroupGotoWarpSequence;
            if (sequence == 0)
                sequence = ++_nextGroupGotoWarpSequence;
            var input = new PendingGroupGotoWarpInput
            {
                Sequence = sequence,
                AvatarId = source.Avatar?.Id ?? 0,
                Lifecycle = source.GroupGotoWarpLifecycle,
                InstanceKey = instanceKey,
                ComponentId = componentId,
                TargetCharSqlId = targetCharSqlId,
                TargetLogin = target.LoginName ?? string.Empty,
                FixedX = fixedX,
                FixedY = fixedY,
                FixedZ = fixedZ
            };

            source.MessageQueue.EnqueueDeferred(
                () => BuildOwnedGroupGotoWarpUpdate(source, input),
                componentId: componentId);

            foreach (var peerWarp in peerWarps)
            {
                RRConnection capturedViewer = peerWarp.Viewer;
                ushort capturedBehaviorId = peerWarp.BehaviorId;
                var warp = new PeerGroupGotoWarp
                {
                    Source = source, Viewer = capturedViewer, State = peerWarp.State,
                    ComponentId = capturedBehaviorId, OwnerInput = input
                };
                warp.State.LastQueuedMoverBoundary = new WeakReference<PeerMoverBoundary>(warp);
                if (removeZoneSpawnInvulnerability)
                {
                    capturedViewer.MessageQueue.EnqueueDeferred(
                        () => BuildRemoteZoneSpawnInvulnerabilityRemoveUpdate(source, capturedViewer, remoteModifiersId, instanceKey),
                        componentId: remoteModifiersId);
                }
                capturedViewer.MessageQueue.EnqueueDeferred(
                    () => BuildPeerGroupGotoWarpUpdate(warp),
                    componentId: capturedBehaviorId);
            }

            Debug.LogError($"[GROUP-GOTO-WARP] state=queued seq={sequence} source={source.LoginName} target={target.LoginName} targetCharSqlId={targetCharSqlId} component={componentId} instance='{instanceKey}' posFixed=({fixedX},{fixedY},{fixedZ}) receiveTick={_combatTick} peers={peerWarps.Count} sourceFunction=GroupClient::gotoMember@0x005F78E0->WarpTo::readInit@0x00531F00");
            return true;
        }

        private byte[] BuildRemoteZoneSpawnInvulnerabilityRemoveUpdate(RRConnection source, RRConnection viewer, ushort componentId, string instanceKey)
        {
            if (source == null
                || viewer == null
                || !source.IsConnected
                || !source.IsSpawned
                || !source.AllowFlush
                || !viewer.IsConnected
                || !viewer.IsSpawned
                || !viewer.AllowFlush
                || componentId == 0
                || source.ReplicaModId != componentId
                || !IsSameMovementRuntime(viewer, source)
                || !string.Equals(RoomRuntime.NormalizeInstanceKey(ResolveConnectionInstanceKey(source)), instanceKey, StringComparison.OrdinalIgnoreCase))
                return Array.Empty<byte>();

            var writer = new LEWriter();
            writer.WriteByte(0x35);
            writer.WriteUInt16(componentId);
            writer.WriteByte(0x01);
            writer.WriteUInt32(ZoneSpawnInvulnerabilityModifierId);
            return TryWriteRemoteAvatarEntitySynchInfo(source, writer, componentId, 0x01, "GROUP-GOTO-ZONE-INVULN-REMOVE")
                ? writer.ToArray()
                : Array.Empty<byte>();
        }

        private byte[] BuildGroupGotoWarpUpdate(RRConnection source, RRConnection viewer, ushort componentId, string instanceKey, int fixedX, int fixedY, int fixedZ)
        {
            if (source == null
                || !source.IsConnected
                || !source.IsSpawned
                || !source.AllowFlush
                || componentId == 0
                || !string.Equals(RoomRuntime.NormalizeInstanceKey(ResolveConnectionInstanceKey(source)), instanceKey, StringComparison.OrdinalIgnoreCase))
                return Array.Empty<byte>();
            if (viewer != null)
            {
                if (!viewer.IsConnected
                    || !viewer.IsSpawned
                    || !viewer.AllowFlush
                    || !IsSameMovementRuntime(viewer, source)
                    || !TryResolveRemoteBehaviorForViewer(viewer, source, out ushort currentBehaviorId)
                    || currentBehaviorId != componentId)
                    return Array.Empty<byte>();
            }
            else if (ResolveClientControlComponentId(source, 0) != componentId)
            {
                return Array.Empty<byte>();
            }

            var writer = new LEWriter();
            writer.WriteByte(0x35);
            writer.WriteUInt16(componentId);
            writer.WriteByte(0x04);
            writer.WriteByte(0x11);
            writer.WriteByte(0x00);
            writer.WriteInt32(fixedX);
            writer.WriteInt32(fixedY);
            writer.WriteInt32(fixedZ);
            bool suffixWritten = viewer == null
                ? TryWriteEntitySynchForComponent(source, writer, componentId, 0x04, EntitySynchInfoContext.PlayerActionResponse, "GROUP-GOTO-WARP-OWNER")
                : TryWriteRemoteAvatarEntitySynchInfo(source, writer, componentId, 0x04, "GROUP-GOTO-WARP-PEER");
            return suffixWritten ? writer.ToArray() : Array.Empty<byte>();
        }

        private byte[] BuildOwnedGroupGotoWarpUpdate(RRConnection source, PendingGroupGotoWarpInput input)
        {
            if (!IsGroupGotoWarpInputCurrent(input, source))
                return Array.Empty<byte>();
            byte[] message = BuildGroupGotoWarpUpdate(source, null, input.ComponentId, input.InstanceKey, input.FixedX, input.FixedY, input.FixedZ);
            if (message.Length != 0)
                _groupGotoWarpMessages.Add(message, input);
            return message;
        }

        private byte[] BuildPeerGroupGotoWarpUpdate(PeerGroupGotoWarp warp)
        {
            PendingGroupGotoWarpInput input = warp.OwnerInput;
            if (!IsGroupGotoWarpInputCurrent(input, warp.Source)
                || !ReferenceEquals(GetRemotePeerActionState(warp.Viewer, warp.Source, false), warp.State))
                return Array.Empty<byte>();
            byte[] message = BuildGroupGotoWarpUpdate(warp.Source, warp.Viewer, warp.ComponentId, input.InstanceKey, input.FixedX, input.FixedY, input.FixedZ);
            if (message.Length != 0)
                _peerMoverBoundaries.Add(message, warp);
            return message;
        }

        private bool IsGroupGotoWarpInputCurrent(PendingGroupGotoWarpInput input, RRConnection conn)
        {
            return conn != null
                && conn.IsConnected
                && conn.IsSpawned
                && conn.TickUpdatesActive
                && conn.AllowFlush
                && input.AvatarId != 0
                && conn.Avatar?.Id == input.AvatarId
                && conn.GroupGotoWarpLifecycle == input.Lifecycle
                && ResolveClientControlComponentId(conn, 0) == input.ComponentId
                && string.Equals(RoomRuntime.NormalizeInstanceKey(ResolveConnectionInstanceKey(conn)), input.InstanceKey, StringComparison.OrdinalIgnoreCase);
        }

        private void ApplyGroupGotoWarp(RRConnection source, PendingGroupGotoWarpInput input, uint simulationTick)
        {
            bool replacingCurrentAction = source.HasActiveUseTarget || source.UsePositionActionMirrored;
            bool updateObservedMover = ResolveCanonicalUnitFollowClientViewer(source) == null;
            ClearZoneSpawnInvulnerability(source, "GROUP-GOTO");
            CancelUseTargetMoving(source, "group-goto-warp", false);
            ClearUseTarget(source);
            DiscardPendingUseTargetBehaviorAction(source, "GroupGoto-replaces-pending-action");
            DiscardPendingPlayerUsePositionWeaponBehaviorAction(source, "GroupGoto-replaces-pending-action");
            DiscardPendingPlayerSpellBehaviorAction(source, 0, "GroupGoto-replaces-pending-action");
            Combat.WeaponUseRuntime.Instance.ClearConnection(source.ConnId.ToString());
            if (source.Avatar != null)
                CombatRuntime.Instance.SetPlayerActiveClientAttack((uint)source.Avatar.Id, false);
            source.UsePositionActionMirrored = false;
            source.UsePositionActionStoppedFollowClient = false;
            source.UsePositionActionComponentId = 0;
            source.UsePositionManipulatorId = 0;
            source.UsePositionActionSessionId = 0;
            source.UsePositionActionTargetFixedX = 0;
            source.UsePositionActionTargetFixedY = 0;
            source.UsePositionActionTargetFixedZ = 0;
            source.UsePositionActionApplyTick = 0;
            source.UsePositionActionBusyUntilTick = 0;
            source.UsePositionWeaponAction = false;
            source.UsePositionActionAdmissionFollowClientRecords = 0;

            if (replacingCurrentAction && source.UnitFollowClientClientControlEnabled)
                RemarryAvatarMovementLanes(source, "Behavior::doInterruptLocal@0x00515290->Behavior::stopAction@0x00515E00", updateObservedMover);
            if (source.OwnerUnitBehaviorMoverMode == UnitMover.FollowClientMode)
                ResetOwnerFollowClientGeneration(source);

            int headingFixed = source.PlayerHeadingFixed;
            source.PlayerPosFixedX = input.FixedX;
            source.PlayerPosFixedY = input.FixedY;
            source.PlayerPosFixedZ = input.FixedZ;
            source.HasLivePlayerPosition = true;
            source.LivePlayerPosFixedX = input.FixedX;
            source.LivePlayerPosFixedY = input.FixedY;
            source.LivePlayerPosFixedZ = input.FixedZ;
            source.LivePlayerHeadingFixed = headingFixed;
            source.LivePlayerMovingThisFrame = false;
            source.AvatarAggroSampleQueue.Clear();
            source.AggroSamplePosFixedX = input.FixedX;
            source.AggroSamplePosFixedY = input.FixedY;
            source.LastRawMoveCount = 0;
            source.LastRawMoveData = null;
            SetAvatarPositionLanes(source, input.FixedX, input.FixedY, input.FixedZ, headingFixed, true, updateObservedMover);
            source.MessageQueue.ResetNativeMoverAdmission(input.ComponentId);

            if (source.Avatar != null)
                CombatRuntime.Instance.UpdatePlayerPositionFixed((uint)source.Avatar.Id, input.FixedX, input.FixedY, input.FixedZ);
            if (source.UnitFollowClientClientControlEnabled)
                RemarryAvatarMovementLanes(source, "WarpTo::update@0x00531CD0->Behavior::stopAction@0x00515E00", updateObservedMover);
            else if (updateObservedMover)
                SyncReflectedAvatarCombatPosition(source);
            Debug.LogError($"[GROUP-GOTO-WARP] state=applied seq={input.Sequence} source={source.LoginName} target={input.TargetLogin} targetCharSqlId={input.TargetCharSqlId} component={input.ComponentId} instance='{input.InstanceKey}' posFixed=({input.FixedX},{input.FixedY},{input.FixedZ}) headingFixed={headingFixed} simulationTick={simulationTick} sourceFunction=WarpTo::update@0x00531CD0->Unit::setPosition@0x00508DF0");
        }

        private void AdmitOwnerGroupGotoWarp(PendingClientActionInputBatch batch, PendingGroupGotoWarpInput input, uint simulationTick)
        {
            RRConnection source = batch.Connection;
            if (!IsPendingOwnerInputCurrent(batch) || !IsGroupGotoWarpInputCurrent(input, source))
                return;
            if (CombatRuntime.Instance.GetPlayer(input.AvatarId) is { IsAlive: false }
                || source.AvatarSpawnUpdatesRemaining != 0)
                return;
            ApplyGroupGotoWarp(source, input, simulationTick);
        }










        private void HandleGroupClientChannel(RRConnection conn, byte messageType, byte[] data)
        {
            string hex = data != null ? BitConverter.ToString(data, 0, Math.Min(data.Length, 60)) : "null";
            Debug.LogError($"[GROUP-CH0B]  RECEIVED from {conn.LoginName}: type=0x{messageType:X2} len={data?.Length ?? 0} hex={hex}");

            var reader = (data != null && data.Length > 0) ? new LEReader(data) : null;

            try
            {
                switch (messageType)
                {

                    case 0x16:
                        {
                            if (reader == null) { Debug.LogError("[GROUP-CH0B] 0x16 no data"); break; }
                            string targetName = reader.ReadCString();
                            Debug.LogError($"[GROUP-CH0B] INVITE BY NAME '{targetName}' from {conn.LoginName}");
                            var target = FindConnectionByName(targetName);
                            if (target == null)
                            {
                                Debug.LogError($"[GROUP-CH0B] Target '{targetName}' not found online");
                                break;
                            }

                            if (!GroupDirectory.Instance.IsInGroup(conn.ConnId))
                            {
                                GroupDirectory.Instance.CreateGroup(conn.ConnId, conn.LoginName, conn.LoginName);
                                var newGroup = GroupDirectory.Instance.GetGroupForConn(conn.ConnId);
                                if (newGroup != null)
                                    SendGroupConnectedToAll(newGroup);
                            }

                            if (GroupDirectory.Instance.InvitePlayer(conn.ConnId, target.ConnId))
                            {
                                var group = GroupDirectory.Instance.GetGroupForConn(conn.ConnId);
                                uint inviterCharId = 0;
                                string inviterName = conn.LoginName;
                                if (_selectedCharacter.TryGetValue(conn.LoginName, out var inviterChar))
                                {
                                    inviterCharId = (uint)inviterChar.Id;
                                    inviterName = inviterChar.Name ?? inviterName;
                                }
                                byte[] invitePacket = GroupPackets.BuildProcessInvitation(
                                    inviterCharId, group.GroupId, inviterName, 0x00);
                                SendToClient(target, invitePacket);
                                Debug.LogError($"[GROUP] Sent processInvitation(0x32) to {target.LoginName}: inviteId=0x{inviterCharId:X8} groupId={group.GroupId} name='{inviterName}'");

                                SendSystemMessage(conn, $"Invite sent to {targetName}.");
                            }
                            break;
                        }

                    case 0x12:
                        {
                            if (reader == null) { Debug.LogError("[GROUP-CH0B] 0x12 no data"); break; }
                            uint targetId = reader.ReadUInt32();
                            Debug.LogError($"[GROUP-CH0B] INVITE BY ID 0x{targetId:X8} from {conn.LoginName}");
                            RRConnection targetById = null;
                            foreach (var candidate in GetConnectionInsertionOrderSnapshot())
                            {
                                if (candidate == null || candidate == conn || !candidate.IsConnected) continue;
                                if (GetCharSqlId(candidate) == targetId) { targetById = candidate; break; }
                            }
                            if (targetById == null)
                            {
                                Debug.LogError($"[GROUP-CH0B] Target charId 0x{targetId:X8} not found online");
                                break;
                            }

                            if (!GroupDirectory.Instance.IsInGroup(conn.ConnId))
                            {
                                GroupDirectory.Instance.CreateGroup(conn.ConnId, conn.LoginName, conn.LoginName);
                                var newGroup = GroupDirectory.Instance.GetGroupForConn(conn.ConnId);
                                if (newGroup != null)
                                    SendGroupConnectedToAll(newGroup);
                            }

                            if (GroupDirectory.Instance.InvitePlayer(conn.ConnId, targetById.ConnId))
                            {
                                var group = GroupDirectory.Instance.GetGroupForConn(conn.ConnId);
                                uint inviterCharId = 0;
                                string inviterName = conn.LoginName;
                                if (_selectedCharacter.TryGetValue(conn.LoginName, out var inviterChar))
                                {
                                    inviterCharId = (uint)inviterChar.Id;
                                    inviterName = inviterChar.Name ?? inviterName;
                                }
                                byte[] invitePacket = GroupPackets.BuildProcessInvitation(
                                    inviterCharId, group.GroupId, inviterName, 0x00);
                                SendToClient(targetById, invitePacket);
                                Debug.LogError($"[GROUP] Sent processInvitation(0x32) to {targetById.LoginName}: inviteId=0x{inviterCharId:X8} groupId={group.GroupId} name='{inviterName}'");
                                SendSystemMessage(conn, $"Invite sent to {targetById.LoginName}.");
                            }
                            break;
                        }

                    case 0x20:
                        {
                            uint inviteId = reader?.ReadUInt32() ?? 0;
                            Debug.LogError($"[GROUP-CH0B] ACCEPT invite (inviteId=0x{inviteId:X8}) from {conn.LoginName}");
                            var group = GroupDirectory.Instance.AcceptInvite(conn.ConnId, conn.LoginName, conn.LoginName);
                            if (group != null)
                            {
                                SendGroupConnectedToAll(group);
                                SendGroupHealthToAll(group);
                                if (group.IsOpen)
                                    SocialRuntime.Instance.PushWhoListToAll(SendSocialViaAuth);
                                Debug.LogError($"[GROUP] Group {group.GroupId} formed with {group.Members.Count} members");
                            }
                            break;
                        }

                    case 0x21:
                        {
                            uint inviteId = reader?.ReadUInt32() ?? 0;
                            Debug.LogError($"[GROUP-CH0B] DECLINE invite (inviteId=0x{inviteId:X8}) from {conn.LoginName}");
                            GroupDirectory.Instance.DeclineInvite(conn.ConnId);
                            break;
                        }

                    case 0x22:
                        {
                            Debug.LogError($"[GROUP-CH0B] LEAVE group from {conn.LoginName}");
                            var leaveGroup = GroupDirectory.Instance.GetGroupForConn(conn.ConnId);
                            bool wasLeader = (leaveGroup != null && leaveGroup.LeaderConnId == conn.ConnId);
                            SendGroupRemoveUser(conn);
                            GroupDirectory.Instance.LeaveGroup(conn.ConnId);
                            conn.GroupConnectedSent = false;

                            SendSoloGroupState(conn);

                            if (leaveGroup != null && leaveGroup.Members.Count > 0)
                            {
                                if (leaveGroup.Members.Count == 1)
                                {
                                    var lastConn = FindConnectionById(leaveGroup.Members[0].ConnId);
                                    if (lastConn != null)
                                    {
                                        SendSoloGroupState(lastConn);
                                        lastConn.GroupConnectedSent = false;
                                    }
                                    GroupDirectory.Instance.LeaveGroup(leaveGroup.Members[0].ConnId);
                                }
                                else
                                {
                                    if (wasLeader)
                                    {
                                        foreach (var remainingMember in leaveGroup.Members)
                                        {
                                            var remainingMemberConnection = FindConnectionById(remainingMember.ConnId);
                                            if (remainingMemberConnection != null) remainingMemberConnection.GroupConnectedSent = false;
                                        }
                                    }
                                    SendGroupConnectedToAll(leaveGroup);
                                }
                            }
                            SocialRuntime.Instance.PushWhoListToAll(SendSocialViaAuth);
                            break;
                        }

                    case 0x14:
                        {
                            if (reader == null) break;
                            uint kickId = reader.ReadUInt32();
                            Debug.LogError($"[GROUP-CH0B] KICK member 0x{kickId:X8} from {conn.LoginName}");
                            var group = GroupDirectory.Instance.GetGroupForConn(conn.ConnId);
                            if (group == null || group.LeaderConnId != conn.ConnId) break;
                            RRConnection kickTarget = FindGroupMemberByCharSqlId(group, kickId);
                            if (kickTarget == null || kickTarget.ConnId == conn.ConnId) break;
                            byte[] kickPacket = GroupPackets.BuildProcessRemoveUser(group.GroupId, kickId);
                            foreach (var member in group.Members)
                            {
                                var memberConnection = FindConnectionById(member.ConnId);
                                if (memberConnection != null) SendToClient(memberConnection, kickPacket);
                            }
                            GroupDirectory.Instance.LeaveGroup(kickTarget.ConnId);
                            kickTarget.GroupConnectedSent = false;
                            SendSoloGroupState(kickTarget);
                            if (group.Members.Count == 1)
                            {
                                var lastConn = FindConnectionById(group.Members[0].ConnId);
                                if (lastConn != null)
                                {
                                    SendSoloGroupState(lastConn);
                                    lastConn.GroupConnectedSent = false;
                                }
                                GroupDirectory.Instance.LeaveGroup(group.Members[0].ConnId);
                            }
                            else
                            {
                                SendGroupConnectedToAll(group);
                            }
                            SocialRuntime.Instance.PushWhoListToAll(SendSocialViaAuth);
                            Debug.LogError($"[GROUP] Kicked charSqlId=0x{kickId:X8} from group {group.GroupId}");
                            break;
                        }

                    case 0x15:
                        {
                            if (reader == null) break;
                            uint newLeaderId = reader.ReadUInt32();
                            Debug.LogError($"[GROUP-CH0B] SET LEADER 0x{newLeaderId:X8} from {conn.LoginName}");
                            var group = GroupDirectory.Instance.GetGroupForConn(conn.ConnId);
                            if (group == null || group.LeaderConnId != conn.ConnId) break;
                            RRConnection newLeaderConn = FindGroupMemberByCharSqlId(group, newLeaderId);
                            if (newLeaderConn == null) break;
                            int newLeaderConnId = newLeaderConn.ConnId;
                            GroupDirectory.Instance.SetLeader(conn.ConnId, newLeaderConnId);
                            byte[] setLeaderPacket = GroupPackets.BuildProcessSetLeader(group.GroupId, newLeaderId, group.MonsterDifficulty);
                            foreach (var member in group.Members)
                            {
                                var memberConnection = FindConnectionById(member.ConnId);
                                if (memberConnection != null)
                                    SendToClient(memberConnection, setLeaderPacket);
                            }
                            SocialRuntime.Instance.PushWhoListToAll(SendSocialViaAuth);
                            Debug.LogError($"[GROUP] processSetLeader group={group.GroupId} newLeader=0x{newLeaderId:X8}");
                            break;
                        }

                    case 0x17:
                        HandleMonsterDifficultyRequest(conn, reader);
                        break;

                    case 0x24:
                        {
                            if (reader == null) break;
                            byte flag = reader.ReadByte();
                            Debug.LogError($"[GROUP-CH0B] SET OPEN GROUP flag={flag} from {conn.LoginName}");
                            var group = GroupDirectory.Instance.GetGroupForConn(conn.ConnId);
                            if (group != null)
                            {
                                group.IsOpen = (flag != 0);
                                SendGroupConnectedToAll(group);
                                SocialRuntime.Instance.PushWhoListToAll(SendSocialViaAuth);
                            }
                            break;
                        }

                    case 0x26:
                        {
                            Debug.LogError($"[GROUP-CH0B] RESET INSTANCES from {conn.LoginName}");
                            var resetGroup = GroupDirectory.Instance.GetGroupForConn(conn.ConnId);
                            if (resetGroup != null && resetGroup.LeaderConnId != conn.ConnId)
                            {
                                SendSystemMessage(conn, "Only the party leader can reset dungeon instances.");
                                break;
                            }
                            GroupDirectory.Instance.ResetInstances(conn.ConnId);
                            int soloReset = ResetSoloDungeonInstances(conn);
                            SendSystemMessage(conn, soloReset > 0
                                ? "Dungeon instances reset. Re-enter to get a new layout."
                                : "Dungeon instances reset.");
                            break;
                        }

                    case 0x28:
                        {
                            if (reader == null) break;
                            byte mode = reader.ReadByte();
                            Debug.LogError($"[GROUP-CH0B] SET INVITE MODE {mode} from {conn.LoginName}");
                            var group = GroupDirectory.Instance.GetGroupForConn(conn.ConnId);
                            if (group != null)
                                group.InviteMode = mode;
                            SendToClient(conn, GroupPackets.BuildChangedInviteMode(mode));
                            break;
                        }

                    case 0x27:
                        {
                            if (reader == null) break;
                            uint gotoId = reader.ReadUInt32();
                            Debug.LogError($"[GROUP-CH0B] GOTO member 0x{gotoId:X8} from {conn.LoginName}");
                            var group = GroupDirectory.Instance.GetGroupForConn(conn.ConnId);
                            if (group == null) break;
                            RRConnection gotoTarget = FindGroupMemberByCharSqlId(group, gotoId);
                            if (gotoTarget == null
                                || gotoTarget.ConnId == conn.ConnId
                                || !gotoTarget.IsConnected
                                || !gotoTarget.IsSpawned
                                || !gotoTarget.TickUpdatesActive
                                || !gotoTarget.AllowFlush)
                            {
                                Debug.LogError($"[GROUP-GOTO] state=rejected source={conn.LoginName} targetCharSqlId={gotoId} reason=target-unavailable");
                                break;
                            }
                            string targetZone = gotoTarget.CurrentZoneName ?? "tutorial";
                            int gotoFixedX = gotoTarget.HasLivePlayerPosition ? gotoTarget.LivePlayerPosFixedX : gotoTarget.PlayerPosFixedX;
                            int gotoFixedY = gotoTarget.HasLivePlayerPosition ? gotoTarget.LivePlayerPosFixedY : gotoTarget.PlayerPosFixedY;
                            int gotoFixedZ = gotoTarget.HasLivePlayerPosition ? gotoTarget.LivePlayerPosFixedZ : gotoTarget.PlayerPosFixedZ;
                            if (IsSameMovementRuntime(conn, gotoTarget))
                            {
                                bool queued = QueueGroupGotoWarp(conn, gotoTarget, gotoId, gotoFixedX, gotoFixedY, gotoFixedZ);
                                Debug.LogError($"[GROUP-GOTO] state={(queued ? "warp-queued" : "rejected")} source={conn.LoginName} target={gotoTarget.LoginName} targetCharSqlId={gotoId} mode=same-runtime posFixed=({gotoFixedX},{gotoFixedY},{gotoFixedZ})");
                                break;
                            }
                            Debug.LogError($"[GROUP-GOTO] state=zone-transition source={conn.LoginName} target={gotoTarget.LoginName} targetCharSqlId={gotoId} zone='{targetZone}' posFixed=({gotoFixedX},{gotoFixedY},{gotoFixedZ})");
                            ChangeZoneToPosition(conn, targetZone, gotoFixedX, gotoFixedY, gotoFixedZ);
                            break;
                        }

                    case 0x29:
                        Debug.LogError($"[PVP] {conn.LoginName} entering PVP hub zone");
                        HandleEnterPvpZone(conn);
                        break;

                    case 0x2A:
                        Debug.LogError($"[PVP] {conn.LoginName} requesting PVP match");
                        HandleRequestPvpMatch(conn, data);
                        break;

                    case 0x2B:
                        Debug.LogError($"[PVP] {conn.LoginName} cancelling PVP queue");
                        HandleCancelPvpMatch(conn);
                        break;

                    case 0x2C:
                        Debug.LogError($"[PVP] {conn.LoginName} leaving PVP system");
                        HandleLeavePvp(conn);
                        break;

                    case 0x2D:
                        {
                            if (reader == null || data.Length < 4) { Debug.LogError("[PVP] 0x2D no data"); break; }
                            uint targetCharSqlId = reader.ReadUInt32();
                            Debug.LogError($"[PVP-DUEL] {conn.LoginName} requests duel with CharSQLID {targetCharSqlId}");
                            HandleDuelRequest(conn, targetCharSqlId);
                            break;
                        }

                    case 0x2E:
                        {
                            Debug.LogError($"[PVP-DUEL] {conn.LoginName} accepts duel");
                            HandleDuelAccept(conn);
                            break;
                        }

                    case 0x2F:
                        {
                            Debug.LogError($"[PVP-DUEL] {conn.LoginName} declines duel");
                            HandleDuelDecline(conn);
                            break;
                        }

                    default:
                        Debug.LogError($"[GROUP-CH0B] unhandled type=0x{messageType:X2}");
                        break;
                }
            }
            catch (Exception ex)
            {
                Debug.LogError($"[GROUP-CH0B] type=0x{messageType:X2} state=failed message='{ex.Message}' stack='{ex.StackTrace}'");
            }
        }

        private readonly Gameplay.DuelRuntime _duelRuntime = new Gameplay.DuelRuntime();
    }
}
