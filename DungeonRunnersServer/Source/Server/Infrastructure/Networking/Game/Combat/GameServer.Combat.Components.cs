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
        private void HandleComponentUpdate(RRConnection conn, LEReader reader)
        {
            try
            {
                if (reader.Remaining < 3)
                {
                    Debug.LogError($"[COMPONENT] state=short remaining={reader.Remaining}");
                    return;
                }
                ushort componentId = reader.ReadUInt16();
                byte subMessage = reader.ReadByte();
                Combat.Monster componentMonster = ResolveMonsterForConnectionComponent(conn, componentId);
                bool componentIsMonster = componentMonster != null;
                bool componentIsPlayerOwned = IsAvatarOrAvatarComponentId(conn, componentId);
                if (componentId == conn.QuestManagerId && subMessage >= 0x01 && subMessage <= 0x06)
                {
                    HandleQuestRequest(conn, subMessage, reader);
                    return;
                }


                if (VerbosePacketLogging && subMessage >= 0x30 && subMessage <= 0x3F)
                {
                    byte[] detailRaw = reader.PeekRemaining();
                    string detailHex = detailRaw.Length > 0 ? BitConverter.ToString(detailRaw) : "(empty)";
                    Debug.LogError($"[DETAIL-0x3x] cid=0x{componentId:X4} sub=0x{subMessage:X2} remaining={detailRaw.Length} hex={detailHex}");
                }
                if (subMessage == 0x64)
                {
                    if (componentIsMonster)
                    {
                        HandleMonsterStateMachineUpdate(conn, reader, componentId);
                        return;
                    }

                    bool componentIsBlingGnome = EntitySynchInfoAuthority.Instance.IsBlingGnomeComponent(componentId);
                    if (!componentIsBlingGnome && !componentIsPlayerOwned)
                    {
                        Debug.LogError($"[PLAYER-STATE] state=discarded reason=unknown-source-component component={componentId} conn={conn?.ConnId ?? 0}");
                        return;
                    }

                    if (reader.Remaining >= 1)
                    {
                        byte flags = reader.ReadByte();
                        ushort messageType = 0xFFFF;
                        ushort scope = 0xFFFF;
                        ushort target = 0;
                        uint value = 0;

                        if ((flags & 0x02) != 0 && reader.Remaining >= 2)
                            messageType = reader.ReadUInt16();
                        if ((flags & 0x04) != 0 && reader.Remaining >= 2)
                            scope = reader.ReadUInt16();
                        if ((flags & 0x08) != 0 && reader.Remaining >= 2)
                            target = reader.ReadUInt16();
                        if ((flags & 0x20) != 0 && reader.Remaining >= 4)
                            value = reader.ReadUInt32();
                        if ((flags & 0x10) != 0 && reader.Remaining >= 2)
                        {
                            ushort extraWordCount = reader.ReadUInt16();
                            for (int wordIndex = 0; wordIndex < extraWordCount && reader.Remaining >= 2; wordIndex++)
                                reader.ReadUInt16();
                        }

                        if (reader.Remaining >= 1)
                        {
                            byte entitySynchInfoFlags = reader.ReadByte();
                            if ((entitySynchInfoFlags & 0x02) != 0 && reader.Remaining >= 4)
                            {
                                uint entitySynchInfoHP = reader.ReadUInt32();
                                if (componentIsBlingGnome)
                                    EntitySynchInfoAuthority.Instance.ObserveClientBlingGnomeHP(conn, componentId, entitySynchInfoHP, "GNOME-SM-HP-0x64");
                                else
                                    ObserveClientPlayerHP(conn, entitySynchInfoHP, "PLAYER-STATE-ENTITY-SYNCH-INFO");
                            }
                        }

                        if (VerbosePacketLogging) Debug.LogError($"[PLAYER-STATE] cid={componentId} flags=0x{flags:X2} type={messageType} value={value}");

                        if (messageType == 0x1C)
                        {
                            var playerState = GetPlayerState(conn.ConnId.ToString());
                            if (playerState != null)
                            {
                                Debug.LogError($"[LEVEL-UP-0x1C] state=confirmed level={playerState.Level} xp={playerState.Experience}");
                            }
                        }
                    }
                    return;
                }

                if (subMessage == 0x65)
                {
                    if (componentIsMonster)
                    {
                        try
                        {
                            if (reader.Remaining > 0)
                            {
                                byte[] rawPeek = reader.PeekRemaining();
                                if (VerbosePacketLogging) Debug.LogError($"[MONSTER-0x65] cid={componentId} remaining={reader.Remaining} raw={BitConverter.ToString(rawPeek)}");
                            }

                            var monster = CombatRuntime.Instance.GetMonsterByComponent(componentId);
                            int componentOffset = CombatRuntime.Instance.GetComponentOffset(componentId);
                            if (monster != null && componentOffset == 1 && reader.Remaining >= 2)
                            {
                                byte sessionId = reader.ReadByte();
                                byte moveCount = reader.ReadByte();
                                int applied = 0;
                                for (int moveIndex = 0; moveIndex < moveCount && reader.Remaining >= 13; moveIndex++)
                                {
                                    byte moveFlags = reader.ReadByte();
                                    int headingRaw = reader.ReadInt32();
                                    int posXRaw = reader.ReadInt32();
                                    int posYRaw = reader.ReadInt32();
                                    monster.SessionId = sessionId;
                                    monster.HeadingFixed = headingRaw;
                                    monster.PosFixedX = posXRaw;
                                    monster.PosFixedY = posYRaw;
                                    if (monster.EntityId <= ushort.MaxValue)
                                    applied++;
                                    if (VerbosePacketLogging) Debug.LogError($"[MONSTER-MOVE-0x65] name='{monster.Name}' cid={componentId} flags=0x{moveFlags:X2} session={sessionId} posFixed8=({monster.PosFixedX},{monster.PosFixedY}) headingFixed={monster.HeadingFixed}");
                                }
                                if (applied != moveCount)
                                    Debug.LogError($"[MONSTER-MOVE-0x65] name='{monster.Name}' cid={componentId} expected={moveCount} applied={applied} remaining={reader.Remaining}");
                            }

                            if (reader.Remaining >= 1)
                            {
                                byte entitySynchInfoFlags = reader.ReadByte();
                                if (VerbosePacketLogging) Debug.LogError($"[MONSTER-0x65] cid={componentId} offset={componentOffset} entitySynchInfoFlags=0x{entitySynchInfoFlags:X2}");

                                if ((entitySynchInfoFlags & 0x02) != 0 && reader.Remaining >= 4)
                                {
                                    uint clientHP = reader.ReadUInt32();
                                    int clientActual = (int)(clientHP / 256);
                                    if (monster != null)
                                    {
                                        int serverActual = (int)(CombatRuntime.Instance.PeekMonsterCurrentHPWire(monster) / 256);
                                        if (VerbosePacketLogging) Debug.LogError($"[MONSTER-0x65] name='{monster.Name}' eid={monster.EntityId} clientHp={clientActual} serverHp={serverActual} delta={serverActual - clientActual}");

                                        CombatRuntime.Instance.ObserveClientMonsterHP(monster, clientHP, "MONSTER-MOVE-HP-0x65");
                                    }
                                    else
                                    {
                                        if (VerbosePacketLogging) Debug.LogError($"[MONSTER-0x65] cid={componentId} state=notFound target=combatRuntime");
                                    }
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            Debug.LogError($"[MONSTER-0x65] parse state=failed message='{ex.Message}'");
                        }
                        return;
                    }

                    if (EntitySynchInfoAuthority.Instance.IsBlingGnomeComponent(componentId))
                    {
                        try
                        {
                            byte sessionId = reader.Remaining >= 1 ? reader.ReadByte() : (byte)0;
                            byte moveCount = reader.Remaining >= 1 ? reader.ReadByte() : (byte)0;
                            for (int moveIndex = 0; moveIndex < moveCount && reader.Remaining >= 13; moveIndex++)
                            {
                                reader.ReadByte();
                                reader.ReadInt32();
                                reader.ReadInt32();
                                reader.ReadInt32();
                            }
                            if (reader.Remaining >= 1)
                            {
                                byte entitySynchInfoFlags = reader.ReadByte();
                                if ((entitySynchInfoFlags & 0x02) != 0 && reader.Remaining >= 4)
                                {
                                    uint clientHP = reader.ReadUInt32();
                                    EntitySynchInfoAuthority.Instance.ObserveClientBlingGnomeHP(conn, componentId, clientHP, "GNOME-MOVE-HP-0x65");
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            Debug.LogError($"[GNOME-0x65] parse state=failed message='{ex.Message}'");
                        }
                        return;
                    }

                    HandleClientMove(conn, reader, componentId);
                    return;
                }
                else if (subMessage == 0x03)
                {
                    HandleCancelAction(conn, reader, componentId);
                }
                else if (subMessage == 0x0A)
                {
                    if (componentId == conn.QuestManagerId)
                    {
                        Debug.LogError("[QUEST-0x0A] action=townPortal source=obelisk");
                        if (conn.HasSavedTownPortal)
                        {
                            Debug.LogError($"[QUEST-0x0A] action=teleport zone={conn.TownPortalZoneName} posFixed=({conn.TownPortalPosFixedX},{conn.TownPortalPosFixedY})");
                            bool returned = ChangeZoneToPosition(conn, conn.TownPortalZoneName,
                                conn.TownPortalPosFixedX, conn.TownPortalPosFixedY, conn.TownPortalPosFixedZ,
                                portalInstanceId: conn.TownPortalInstanceId);
                            if (!returned && ClearStaleSoloWaypoint(conn, ClearTownPortalFromDB))
                                SendSystemMessage(conn, "This waypoint expired with its dungeon instance.");
                        }
                        else
                        {
                            Debug.LogError("[QUEST-0x0A] state=noSavedTownPortal");
                        }
                    }
                }
                else if (subMessage == 0x01)
                {
                    if (!componentIsMonster && !componentIsPlayerOwned)
                    {
                        Debug.LogError($"[ACTION] state=discarded reason=unknown-source-component component={componentId} conn={conn?.ConnId ?? 0}");
                        return;
                    }
                    Debug.LogError($"[SUBMSG-0x01] state=questCheckPassed remaining={reader.Remaining}");

                    byte responseId = reader.ReadByte();
                    Debug.LogError($"[ACTION-READ] responseId={responseId}, remaining={reader.Remaining}");

                    byte actionType = reader.ReadByte();
                    Debug.LogError($"[ACTION-READ] actionType=0x{actionType:X2}, remaining={reader.Remaining}");

                    if (actionType == 0x52 && reader.Remaining <= 2)
                    {
                        byte spellSessionID = reader.Remaining >= 1 ? reader.ReadByte() : (byte)0;
                        byte slotID = reader.Remaining >= 1 ? reader.ReadByte() : (byte)0;
                        Debug.LogError($"[SPELL-0x52] action=selfCast sessionId={spellSessionID} slotId={slotID} componentId={componentId} remaining={reader.Remaining}");
                        // A success response starts the effect on the client. Never acknowledge
                        // a self cast which the simulation will reject at admission.
                        if (componentIsPlayerOwned)
                        {
                            var spell = ResolveSpellFromManip(conn, slotID);
                            if (!SupportsSelfCast(spell, out string rejection))
                            {
                                SkillEffectTracker.RecordPlayerGraph(conn.Avatar?.Id ?? 0, 0, spell?.SkillId, spell?.TargetType,
                                    spell?.OrderedEffects?.Count ?? 0, "rejected", rejection, _combatTick);
                                SendUseTargetActionFailure(conn, componentId, responseId, rejection,
                                    instanceKey: ResolveConnectionInstanceKey(conn));
                                Debug.LogError($"[SPELL-0x52] action=rejected slot={slotID} reason={rejection}");
                                return;
                            }
                        }
                        ClearZoneSpawnInvulnerability(conn, $"ACTION-0x{actionType:X2}");
                        conn.MessageQueue.EnqueueDeferred(
                            () => BuildPlayerSelfCastActionResponse(conn, componentId, responseId, spellSessionID, slotID),
                            retryOnEmpty: true,
                            componentId: componentId);
                        Debug.LogError("[SPELL-0x52] action=enqueue target=actionResponse queue=MessageQueue");

                        if (componentIsPlayerOwned)
                            RelaySelfCastActionToPeers(conn, spellSessionID, slotID, "MP-SELFCAST");

                        if (componentIsPlayerOwned)
                        {
                            PlayerState state52 = GetPlayerState(conn.ConnId.ToString());
                            if (state52 != null)
                                QueuePendingSelfCastAction(conn, state52, slotID, componentId, responseId, spellSessionID);
                        }
                        return;
                    }

                    byte sessionID = reader.ReadByte();
                    Debug.LogError($"[ACTION-READ] sessionID={sessionID}, remaining={reader.Remaining}");

                    ushort targetEntityID = reader.ReadUInt16();
                    Debug.LogError($"[ACTION-READ] targetEntityID={targetEntityID}, remaining={reader.Remaining}");

                    Debug.LogError($"[ACTION] ActionType=0x{actionType:X2}, ResponseId={responseId}, SessionID={sessionID}, Target={targetEntityID}");
                    if (actionType == 0x06 || actionType == 0x50)
                    {
                        conn.ReflectedAvatarMovementStreamAdmitted = false;
                        conn.ReflectedAvatarMovementTerminalRestartPending = false;
                        conn.ReflectedAvatarMovementPostAdmissionBarrierPending = false;
                        conn.ReflectedAvatarMovementIdleBatchBarrierPending = false;
                    }

                    if (actionType == 0x06 && componentIsPlayerOwned && conn.HasActiveUseTarget
                        && BlingGnomeRuntime.Instance.TryResolveGnomeTargetPositionFixed(conn, targetEntityID, out _, out _, out _))
                    {
                        conn.SessionID = sessionID;
                        if (QueueCompanionActivation(conn, componentId, targetEntityID, responseId, sessionID, WritePlayerEntitySynch))
                            RelayTargetActionToPeers(conn, responseId, actionType, sessionID, targetEntityID, "MP-ACTION-06");
                        return;
                    }
                    bool pickupDuringUseTarget = PrepareTargetInteraction(conn, actionType, componentId, targetEntityID);

                    if (actionType == 0x06)
                    {
                        bool targetApproachStarted = false;
                        if (conn.PendingPortalTargetEntityId != 0
                            && conn.PendingPortalTargetEntityId != targetEntityID)
                        {
                            if (conn.UseTargetMovingActive)
                                CancelUseTargetMoving(conn, "portal-new-action", false);
                            else
                                ClearPendingPortalActivation(conn);
                        }
                        if (conn.PendingDroppedItemTargetEntityId != 0
                            && conn.PendingDroppedItemTargetEntityId != targetEntityID)
                        {
                            if (conn.UseTargetMovingActive)
                                CancelUseTargetMoving(conn, "dropped-item-new-action", false);
                            else
                                ClearPendingDroppedItemActivation(conn);
                        }
                        if (conn.PendingWorldEntityChestTargetEntityId != 0
                            && conn.PendingWorldEntityChestTargetEntityId != targetEntityID)
                        {
                            if (conn.UseTargetMovingActive)
                                CancelUseTargetMoving(conn, "world-entity-chest-new-action", false);
                            else
                                ClearPendingWorldEntityChestActivation(conn);
                        }
                        if (conn.PendingCheckpointTargetEntityId != 0
                            && conn.PendingCheckpointTargetEntityId != targetEntityID)
                        {
                            if (conn.UseTargetMovingActive)
                                CancelUseTargetMoving(conn, "checkpoint-new-action", false);
                            else
                                ClearPendingCheckpointActivation(conn);
                        }
                        if (IsDroppedItem(targetEntityID))
                        {
                            Debug.LogError($"[PICKUP] Player activated dropped item. Target={targetEntityID}");
                            if (pickupDuringUseTarget)
                            {
                                conn.SessionID = sessionID;
                                HandleItemRightClickPickup(conn, componentId, targetEntityID, responseId, sessionID);
                            }
                            else
                                targetApproachStarted = !BeginDroppedItemActivation(conn, componentId, targetEntityID, responseId, sessionID);
                        }
                        else if (IsPortal(targetEntityID, out var portal))
                        {
                            Debug.LogError($"[PORTAL] Player clicked portal! Target={targetEntityID} -> {portal.TargetZone}");
                            if (IsPortalActivationReached(conn, portal))
                            {
                                HandlePortalActivation(conn, componentId, targetEntityID, responseId, sessionID, portal);
                            }
                            else
                            {
                                conn.SessionID = sessionID;
                                if (TrackPendingPortalActivation(conn, componentId, targetEntityID, responseId, sessionID, portal))
                                    QueuePortalActivationResponse(conn, componentId, targetEntityID, responseId, sessionID);
                            }
                        }
                        else if (IsChest(targetEntityID, out var chestData))
                        {
                            bool resolvedChestRadius = TryResolveWorldEntityActivationTargetRadiusFixed(chestData.GCType, out int chestTargetRadiusFixed);
                            long chestDistanceSqFixed = long.MaxValue;
                            int chestRangeFixed = 0;
                            bool chestInRange = resolvedChestRadius && IsWithinActivationRangeFixed(
                                conn,
                                chestData.PosFixedX,
                                chestData.PosFixedY,
                                chestTargetRadiusFixed,
                                out chestDistanceSqFixed,
                                out chestRangeFixed);
                            if (!chestInRange)
                            {
                                conn.SessionID = sessionID;
                                QueueTargetActionAck(conn, componentId, targetEntityID, responseId, sessionID, "CHEST");
                                Debug.LogError($"[CHEST] state=2 target=0x{targetEntityID:X4} label='{chestData.Label}' boundsResolved={resolvedChestRadius} distanceSq={chestDistanceSqFixed} range={chestRangeFixed} sourceFunction=Activate::States@0x00522300");
                            }
                            else
                            {
                                Debug.LogError($"[CHEST] Player clicked chest! Target={targetEntityID} ({chestData.Label})");
                                HandleChestActivation(conn, componentId, targetEntityID, responseId, sessionID, chestData);
                            }
                        }
                        else if (IsCheckpoint(targetEntityID, out var checkpoint))
                        {
                            Debug.LogError($"[CHECKPOINT] Player clicked checkpoint! Target={targetEntityID}");
                            targetApproachStarted = !BeginCheckpointActivation(conn, componentId, targetEntityID, responseId, sessionID, checkpoint);
                        }
                        else if (WorldEntitySpawner.Instance.TryGetEntity(targetEntityID, out var weData))
                        {
                            Debug.LogError($"[WORLD-ENTITY] Player clicked {weData.EntityType}: {weData.Label} (id=0x{targetEntityID:X4})");
                            if (weData.IsTeleporter)
                            {
                                HandleTeleporterActivation(conn, componentId, targetEntityID, responseId, sessionID, weData);
                            }
                            else if (weData.IsGate)
                            {
                                QueueTargetActionAck(conn, componentId, targetEntityID, responseId, sessionID, "GATE");
                                HandleQuestWorldEntityActivation(conn, weData);

                                bool isPvpGate = weData.GCType != null &&
                                    weData.GCType.IndexOf("pvp", StringComparison.OrdinalIgnoreCase) >= 0;
                                 SendSystemMessage(conn, isPvpGate
                                     ? "This gate will open once the PVP match begins."
                                     : "The gate is sealed. Defeat the boss to open it.");
                                 Debug.LogError($"[WORLD-ENTITY] gate state=closed reason={(isPvpGate ? "pvp-setup" : "boss-alive")} label={weData.Label}");
                             }
                             else if (weData.IsChest || string.Equals(weData.EntityType, "boss_chest", StringComparison.OrdinalIgnoreCase))
                             {
                                 targetApproachStarted = !BeginWorldEntityChestActivation(
                                     conn,
                                     componentId,
                                     targetEntityID,
                                     responseId,
                                     sessionID,
                                     weData);
                             }
                             else
                             {
                                QueueTargetActionAck(conn, componentId, targetEntityID, responseId, sessionID, "INTERACTIVE");

                                QueueInteractiveActivation(conn, targetEntityID, weData.GCType);
                                Debug.LogError($"[WORLD-ENTITY] Sent NCI activate (0x03/0x0A) for {weData.EntityType}: {weData.Label}");
                                HandleQuestWorldEntityActivation(conn, weData);

                            }
                        }
                        else
                        {
                            Debug.LogError($"[NPC] Player clicked NPC! Target={targetEntityID}");
                            targetApproachStarted = HandleNPCClick(conn, componentId, targetEntityID, responseId, sessionID);
                        }
                        if (!targetApproachStarted && componentIsPlayerOwned && IsKnownTargetActionEntity(conn, targetEntityID))
                        {
                            RelayTargetActionToPeers(conn, responseId, actionType, sessionID, targetEntityID, "MP-ACTION-06");
                        }
                    }
                    else if (actionType == 0x52)
                    {
                        Debug.LogError($"[ACTION]  CHECKPOINT USE (0x52)! Target={targetEntityID}");
                        HandleCheckpointUse(conn, componentId, responseId, sessionID, reader);
                    }
                    else if (actionType == 0xA0)
                    {
                        Debug.LogError($"[ACTION] 0xA0 received (unexpected) target={targetEntityID}");
                    }
                    else if (actionType == 0x50)
                    {
                        byte manipulatorId = sessionID;
                        byte useFlags = (byte)(targetEntityID & 0xFF);
                        byte targetIdLow = (byte)((targetEntityID >> 8) & 0xFF);
                        byte targetIdHigh = reader.ReadByte();
                        ushort actualTargetId = (ushort)(targetIdLow | (targetIdHigh << 8));
                        var gnomeRuntime = BlingGnomeRuntime.Instance;
                        bool isBlingGnomeTarget = gnomeRuntime.TryResolveGnomeTarget(conn, actualTargetId,
                            out uint gnomeEntityId, out ushort gnomeBehaviorId, out bool gnomeBehaviorCreated, out string gnomeTargetReason);
                        Combat.Monster actionTargetMonster = isBlingGnomeTarget ? null : Combat.CombatRuntime.Instance.FindMonsterForTarget(actualTargetId, GetInstanceZoneKey(conn));
                        TryConsumeClientEntitySynchInfoSuffix(conn, reader, "ACTION-0x50-ENTITY-SYNCH-INFO", actionTargetMonster);

                        Debug.LogError($"[ATTACK] 0x50: componentId={componentId}, manipulatorId={manipulatorId}, flags={useFlags}, targetId={actualTargetId}, gnome={gnomeEntityId}, gnomeBehavior={gnomeBehaviorId}, gnomeBehaviorCreated={gnomeBehaviorCreated}, gnomeMatch={gnomeTargetReason}");
                        Combat.SpellData actionSkill = null;
                        string actionSkillRuntimeReason = null;
                        bool actionSkillRuntimeSupported = true;
                        if (componentIsPlayerOwned && useFlags >= 100)
                        {
                            PlayerState actionSkillState = GetPlayerState(conn.ConnId.ToString());
                            actionSkill = actionSkillState != null ? ResolveActionSpell(conn, actionSkillState, useFlags) : null;
                            actionSkillRuntimeSupported = Combat.SpellDatabase.TryValidatePlayerResourceCommitRuntime(actionSkill, out actionSkillRuntimeReason);
                        }
                        if (!actionSkillRuntimeSupported)
                        {
                            SkillEffectTracker.RecordPlayerGraph(conn.Avatar != null ? (uint)conn.Avatar.Id : 0u, actualTargetId, actionSkill?.SkillId, actionSkill?.TargetType, actionSkill?.OrderedEffects?.Count ?? 0, "rejected", actionSkillRuntimeReason, _combatTick);
                            QueueUnresolvedPlayerUseTargetActionInput(conn, componentId, responseId, manipulatorId, useFlags,
                                actualTargetId, actionSkillRuntimeReason ?? "unsupported-player-target-runtime");
                            Debug.LogError($"[SKILL-USE] action=target result=rejected manipId={useFlags} gc={actionSkill?.SkillId ?? "unresolved"} target={actualTargetId} reason={actionSkillRuntimeReason ?? "unsupported-player-target-runtime"} resourceCommit=False sourceFunction=ActiveSkill::validateUse@0x00538710");
                        }
                        else if (isBlingGnomeTarget)
                        {
                            if (!componentIsPlayerOwned || !QueuePendingBlingGnomeActionInput(conn, componentId, responseId, manipulatorId, useFlags, actualTargetId))
                                QueueUnresolvedPlayerUseTargetActionInput(conn, componentId, responseId, manipulatorId, useFlags,
                                    actualTargetId, "invalid-bling-gnome-skill-target");
                        }
                        else if (componentIsMonster)
                        {
                            Debug.LogError($"[ATTACK] source=monster target=player component={componentId} targetId={actualTargetId}");
                            var attackingMonster = Combat.CombatRuntime.Instance.GetMonsterByComponent(componentId);
                            if (attackingMonster != null)
                                Debug.LogError($"[ATTACK] monster='{attackingMonster.Name}' targetPlayer={actualTargetId}");
                            else
                                Debug.LogError($"[ATTACK] no monster for component={componentId}");
                        }
                        else
                        {
                            if (componentId != 0)
                                conn.UnitBehaviorId = componentId;
                            Debug.LogError($"[ATTACK] source=player action=useTarget component={componentId} target={actualTargetId} manip={manipulatorId} flags={useFlags}");
                            long admissionSequence = ReservePlayerUseTargetAction(conn);
                            bool handled = false;
                            try
                            {
                                var monster = actionTargetMonster ?? Combat.CombatRuntime.Instance.FindMonsterForTarget(actualTargetId, GetInstanceZoneKey(conn));
                                if (monster != null)
                                {
                                    handled = QueuePendingPlayerUseTargetActionInput(conn, componentId, responseId, manipulatorId, useFlags, actualTargetId, monster, admissionSequence);
                                }
                                else
                                {
                                    RRConnection targetPlayer = ResolveAvatarTargetOwnerForClient(conn, actualTargetId, out _);
                                    if (targetPlayer != null)
                                    {
                                        if (TryAuthorizePvpUseTarget(conn, targetPlayer, useFlags, out string pvpReason))
                                        {
                                            handled = QueuePendingPlayerUseTargetActionInput(conn, componentId, responseId, manipulatorId, useFlags, actualTargetId, targetPlayer, admissionSequence);
                                        }
                                        else
                                        {
                                            QueueUnresolvedPlayerUseTargetActionInput(conn, componentId, responseId, manipulatorId, useFlags,
                                                actualTargetId, pvpReason ?? "pvp-target-unavailable", admissionSequence);
                                            handled = true;
                                        }
                                    }
                                    else
                                    {
                                        Debug.LogError($"[ATTACK] target={actualTargetId} state=noMonsterOrPlayer");
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                Debug.LogError($"[ATTACK] error={ex.Message}\n{ex.StackTrace}");
                            }

                            if (!handled)
                                QueueUnresolvedPlayerUseTargetActionInput(conn, componentId, responseId, manipulatorId, useFlags,
                                    actualTargetId, null, admissionSequence);
                        }
                    }
                    else if (actionType == 0x51)
                    {
                        byte actionSessionId = sessionID;
                        byte manipulatorId = (byte)(targetEntityID & 0xFF);
                        byte posXByte0 = (byte)((targetEntityID >> 8) & 0xFF);
                        byte[] posRemain = reader.Remaining >= 11 ? reader.ReadBytes(11) : reader.ReadBytes(reader.Remaining);

                        int posX = 0, posY = 0, posZ = 0;
                        if (posRemain.Length >= 11)
                        {
                            posX = posXByte0 | (posRemain[0] << 8) | (posRemain[1] << 16) | (posRemain[2] << 24);
                            posY = posRemain[3] | (posRemain[4] << 8) | (posRemain[5] << 16) | (posRemain[6] << 24);
                            posZ = posRemain[7] | (posRemain[8] << 8) | (posRemain[9] << 16) | (posRemain[10] << 24);
                            if (componentIsPlayerOwned && RngLedger.TraceHealthTicks)
                                Console.WriteLine($"[HEALTH-AIM] tick={_combatTick} session={actionSessionId} skill={manipulatorId} xyz={posX},{posY},{posZ}");
                        }
                        Debug.LogError($"[SPELL-0x51] action=usePosition session={actionSessionId} manipulator={manipulatorId} posFixed=({posX},{posY},{posZ})");

                        PlayerState state = componentIsPlayerOwned ? GetPlayerState(conn.ConnId.ToString()) : null;
                        bool weaponUsePosition = IsBasicWeaponManipulatorId(manipulatorId);
                        var resolvedSpell = state != null && !weaponUsePosition ? ResolveActionSpell(conn, state, manipulatorId) : null;
                        string positionRuntimeReason = null;
                        bool positionRuntimeSupported = weaponUsePosition
                            || Combat.SpellDatabase.TryValidatePlayerUsePositionRuntime(resolvedSpell, out positionRuntimeReason);
                        if (!positionRuntimeSupported)
                        {
                            SkillEffectTracker.RecordPlayerGraph(conn.Avatar != null ? (uint)conn.Avatar.Id : 0u, 0, resolvedSpell?.SkillId, resolvedSpell?.TargetType ?? "POSITION", resolvedSpell?.OrderedEffects?.Count ?? 0, "rejected", positionRuntimeReason, _combatTick);
                            SendUsePositionActionFailure(conn, componentId, responseId, positionRuntimeReason ?? "unsupported-player-position-runtime");
                            Debug.LogError($"[SKILL-USE] action=position result=rejected manipId={manipulatorId} gc={resolvedSpell?.SkillId ?? "unresolved"} reason={positionRuntimeReason ?? "unsupported-player-position-runtime"} resourceCommit=False sourceFunction=UsePosition::validateManipulator@0x00547760->ActiveSkill::validateUse@0x00538710");
                        }
                        else
                        {
                            conn.MessageQueue.EnqueueDeferred(
                                () => BuildPlayerUsePositionActionResponse(conn, componentId, responseId, actionSessionId, manipulatorId, posX, posY, posZ),
                                retryOnEmpty: true,
                                componentId: componentId);
                            if (componentIsPlayerOwned)
                                RelayUsePositionActionToPeers(conn, actionSessionId, manipulatorId, posX, posY, posZ, "MP-SWING-POS");
                            Debug.LogError("[SPELL-0x51] action=enqueue target=actionResponse queue=MessageQueue");


                            if (componentIsPlayerOwned)
                            {
                                if (state != null)
                                {
                                    Debug.LogError($"[SPELL-0x51] manipulator={manipulatorId} spell={resolvedSpell?.DisplayName ?? "NOT RESOLVED"} session={actionSessionId} posFixed=({posX},{posY})");

                                if (weaponUsePosition)
                                {
                                    QueuePendingPlayerUsePositionWeaponActionInput(
                                        conn,
                                        componentId,
                                        responseId,
                                        actionSessionId,
                                        manipulatorId,
                                        posX,
                                        posY,
                                        posZ);
                                }
                                else if (resolvedSpell == null)
                                {
                                    Debug.LogError($"[SPELL-0x51] action=dropUnresolved manipulator={manipulatorId} session={actionSessionId} component={componentId} reason=no-manipulator sourceFunction=UsePosition::getManipulator@0x00547720");
                                }
                                else
                                {
                                    bool weaponProjectileRuntime = resolvedSpell != null
                                        && resolvedSpell.HasImmediateWeaponDamageEffect
                                        && state.WeaponUsesProjectile
                                        && state.WeaponProjectileSizeF32 > 0
                                        && state.WeaponProjectileSpeedF32 > 0;
                                    if (resolvedSpell != null
                                        && (resolvedSpell.ProjectileSizeF32 > 0 && resolvedSpell.ProjectileSpeedF32 > 0
                                            || weaponProjectileRuntime))
                                    {
                                        var pending = CreatePendingSpellProjectileFixed(
                                            conn,
                                            state,
                                            null,
                                            resolvedSpell,
                                            manipulatorId,
                                            manipulatorId,
                                            componentId,
                                            conn.PlayerPosFixedX,
                                            conn.PlayerPosFixedY,
                                            posX,
                                            posY,
                                            true,
                                            0,
                                            true,
                                            false,
                                            0,
                                            responseId,
                                            actionSessionId,
                                            posZ);
                                        _pendingSpells.Enqueue(pending);
                                        Debug.LogError($"[SPELL-0x51] action=queueProjectile spell={resolvedSpell?.DisplayName ?? resolvedSpell?.SkillId ?? "UNKNOWN"} manipulator={manipulatorId} initialTarget=none receivedTick={pending.ActionReceiveTick} fireTick=awaiting-response firstUpdateTick=awaiting-effect delayTicks={pending.ProjectileDelayTicks} hitHintF32={pending.ProjectileHitDistanceF32} speedF32={pending.ProjectileSpeedF32} stepF32={pending.StepDistanceF32} offsetF32={pending.ProjectileOffsetF32} initPreStepF32={pending.InitialDistanceF32} maxDistF32={pending.MaxDistanceF32} seq={pending.Sequence}");
                                    }
                                    else
                                    {
                                        int projectileHitDistanceF32 = 0;
                                        bool ground = resolvedSpell.PlayerEffects?.Kind is PlayerEffectKind.IceBurst or PlayerEffectKind.Ray;
                                        var nearest = ground ? null : ResolvePositionSpellTargetFixed(conn, resolvedSpell, posX, posY, out projectileHitDistanceF32);
                                        if (nearest != null && nearest.IsAlive)
                                        {
                                            nearest.UseTargetCount++;
                                            if (projectileHitDistanceF32 <= 0)
                                            {
                                                uint viewerId = conn.Avatar != null ? (uint)conn.Avatar.Id : 0u;
                                                CombatRuntime.Instance.TryGetMonsterClientVisiblePositionFixed(nearest, viewerId, out int weaponAimFixedX, out int weaponAimFixedY);
                                                projectileHitDistanceF32 = UnitMover.IntSqrt(
                                                    (long)(weaponAimFixedX - conn.PlayerPosFixedX) * (weaponAimFixedX - conn.PlayerPosFixedX)
                                                    + (long)(weaponAimFixedY - conn.PlayerPosFixedY) * (weaponAimFixedY - conn.PlayerPosFixedY));
                                            }
                                        }
                                        projectileHitDistanceF32 = Math.Max(0, projectileHitDistanceF32);
                                        int projectileDelayTicks = ResolveProjectileImpactDelayTicksFixed32(resolvedSpell, state, projectileHitDistanceF32);
                                        _pendingSpells.Enqueue(new PendingSpell
                                        {
                                            Sequence = ++_nextPendingSpellProjectileSequence,
                                            Conn = conn,
                                            State = state,
                                            Monster = nearest,
                                            Spell = resolvedSpell,
                                            ManipId = manipulatorId,
                                            UseFlags = manipulatorId,
                                            ComponentId = componentId,
                                            StartFixedX = conn.PlayerPosFixedX,
                                            StartFixedY = conn.PlayerPosFixedY,
                                            AimFixedX = posX,
                                            AimFixedY = posY,
                                            InstanceKey = GetInstanceZoneKey(conn),
                                            DueTick = 0,
                                            ProjectileHitDistanceF32 = projectileHitDistanceF32,
                                            ProjectileDelayTicks = projectileDelayTicks,
                                            QueuedWithoutInitialTarget = nearest == null,
                                            AwaitingActionResponsePacket = true,
                                            ActionResponseId = responseId,
                                            ActionResponseSessionId = actionSessionId,
                                            ActionAimFixedZ = posZ,
                                            ActionReceiveTick = _combatTick,
                                            SkillUseTick = 0,
                                            StartsAfterSkillsChild = false,
                                            FireTick = 0,
                                            LastUpdateTick = 0
                                        });
                                        Debug.LogError($"[SPELL-0x51] action=queueDamage target='{nearest?.Name ?? "none"}' manipulator={manipulatorId} receivedTick={_combatTick} fireTick=awaiting-response hitDist={FormatFixed8Diagnostic(projectileHitDistanceF32)} speedF32={resolvedSpell?.ProjectileSpeedF32 ?? 0}");
                                    }
                                }
                                }
                            }
                        }
                    }
                    else
                    {
                        Debug.LogError($"[ACTION] Unhandled actionType=0x{actionType:X2} target={targetEntityID}");
                    }

                    if (reader.Remaining >= 1)
                    {
                        TryConsumeClientEntitySynchInfoSuffix(conn, reader, "ACTION-ENTITY-SYNCH-INFO");
                    }

                }
                else if (subMessage == 0x64)
                {
                    Debug.LogError($"[COMPONENT] Client sent 0x64 response - consuming data");
                    HandleClientControlResponse(conn, reader, componentId);
                }
                else if ((subMessage == 0x35 || subMessage == 0x36))
                {
                    string connKey = conn.ConnId.ToString();
                    SavedCharacter savedChar = GetActiveCharacter(conn)?.DeepClone();
                    if (savedChar == null) { while (reader.Remaining > 0) reader.ReadByte(); return; }
                    if (savedChar.hotbarSlots == null) savedChar.hotbarSlots = new List<HotbarSlotEntry>();
                    EnsurePlayerManipulatorMap(connKey);

                    if (subMessage == 0x36 && reader.Remaining >= 4)
                    {
                        List<HotbarSlotEntry> previousHotbarSlots = savedChar.hotbarSlots
                            .Select(entry => new HotbarSlotEntry { slot = entry.slot, skill = entry.skill })
                            .ToList();
                        Dictionary<uint, string> previousManipulatorMap = new Dictionary<uint, string>(_playerManipMap[connKey]);
                        uint slot = reader.ReadUInt32();
                        if (slot > 0x0FFF)
                        {
                            Debug.LogError($"[HOTBAR] REMOVE rejected slot={slot} reason=slot-out-of-range persistenceMutation=False");
                            return;
                        }
                        Debug.LogError($"[HOTBAR] REMOVE slot {slot}");
                        string removedSkill = null;
                        if (_playerManipMap[connKey].ContainsKey(slot))
                        {
                            removedSkill = _playerManipMap[connKey][slot];
                            RemovePlayerManipulator(connKey, slot);
                        }
                        var removedSlotEntry = savedChar.hotbarSlots.FirstOrDefault(h => h.slot == slot);
                        if (removedSkill == null && removedSlotEntry != null)
                            removedSkill = removedSlotEntry.skill;
                        savedChar.hotbarSlots.RemoveAll(h => h.slot == slot);
                        if (removedSkill != null)
                        {
                            List<uint> duplicateSlots = savedChar.hotbarSlots
                                .Where(h => string.Equals(h.skill, removedSkill, StringComparison.OrdinalIgnoreCase))
                                .Select(h => h.slot)
                                .ToList();
                            savedChar.hotbarSlots.RemoveAll(h => string.Equals(h.skill, removedSkill, StringComparison.OrdinalIgnoreCase));
                            for (int duplicateIndex = 0; duplicateIndex < duplicateSlots.Count; duplicateIndex++)
                                RemovePlayerManipulator(connKey, duplicateSlots[duplicateIndex]);
                        }
                        if (!TrySaveCharacterForConn(conn, savedChar, "hotbar-remove"))
                        {
                            savedChar.hotbarSlots = previousHotbarSlots;
                            _playerManipMap[connKey] = previousManipulatorMap;
                            return;
                        }
                        Debug.LogError($"[HOTBAR] Saved remove: slot {slot}, was '{removedSkill}'");

                        if (removedSkill != null &&
                            (removedSkill.IndexOf("BlingGnome", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             removedSkill.IndexOf("SummonBling", StringComparison.OrdinalIgnoreCase) >= 0))
                        {
                            bool stillOnBar = savedChar.hotbarSlots.Any(h =>
                                h.skill.IndexOf("BlingGnome", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                h.skill.IndexOf("SummonBling", StringComparison.OrdinalIgnoreCase) >= 0);
                            if (!stillOnBar && BlingGnomeRuntime.Instance.HasGnome(conn.ConnId))
                            {
                                Debug.LogError($"[HOTBAR] BlingGnome removed from tray - despawning for {conn.LoginName}");
                                BlingGnomeRuntime.Instance.DespawnGnome(conn,
                                    (c, d, t, b) => SendCompressedA(c, d, t, b));
                            }
                        }

                        ushort manipulatorsComponentId = 0;
                        if (_playerManipulatorsIds.TryGetValue(connKey, out ushort resolvedManipulatorsComponentId))
                            manipulatorsComponentId = resolvedManipulatorsComponentId;
                        if (manipulatorsComponentId != 0 && removedSkill != null)
                        {
                            var hotbarRemoveMessage = new LEWriter();
                            hotbarRemoveMessage.WriteByte(0x35);
                            hotbarRemoveMessage.WriteUInt16(manipulatorsComponentId);
                            hotbarRemoveMessage.WriteByte(0x01);
                            hotbarRemoveMessage.WriteUInt32(slot);
                            bool hotbarRemoveQueued;
                            lock (conn.SendLock)
                            {
                                byte[] hotbarRemovePrefix = hotbarRemoveMessage.ToArray();
                                hotbarRemoveQueued = IsPassiveSkill(removedSkill)
                                    ? QueueHotbarPassiveResponse(conn, hotbarRemovePrefix, manipulatorsComponentId, savedChar)
                                    : QueueSimulationComponentUpdate(conn, manipulatorsComponentId, () => BuildHotbarResponse(conn, hotbarRemovePrefix));
                            }
                            Debug.LogError($"[HOTBAR-MANIP] Queued={hotbarRemoveQueued} Remove slot={slot} '{removedSkill}'");
                        }
                        else if (IsPassiveSkill(removedSkill))
                            Debug.LogError($"[HOTBAR-MANIP] Queued=False Remove slot={slot} '{removedSkill}' reason=missing-manipulators-component");
                    }
                    else if (subMessage == 0x35 && reader.Remaining >= 9)
                    {
                        uint slot = reader.ReadUInt32();
                        byte typeFlag = reader.ReadByte();
                        uint gcHash = reader.ReadUInt32();
                        if (slot > 0x0FFF)
                        {
                            Debug.LogError($"[HOTBAR] PLACE rejected slot={slot} reason=slot-out-of-range persistenceMutation=False");
                            return;
                        }
                        Debug.LogError($"[HOTBAR] PLACE slot {slot} hash=0x{gcHash:X8}");

                        string skillGcClass = null;
                        if (_skillHashToGcClass.TryGetValue(gcHash, out string resolvedSkillGcClass))
                            skillGcClass = resolvedSkillGcClass;
                        if (skillGcClass != null)
                        {
                            if (IsPassiveSkill(skillGcClass)
                                && !PassiveAttributeModifiers.TryValidateRuntime(skillGcClass, out string passiveRuntimeReason))
                            {
                                SkillEffectTracker.RecordPlayerGraph(conn.Avatar != null ? (uint)conn.Avatar.Id : 0u, 0, skillGcClass, "PASSIVE", 0, "rejected", passiveRuntimeReason, _combatTick);
                                SendSystemMessage(conn, $"Skill nelze použít: {passiveRuntimeReason ?? "unsupported-passive-runtime"}");
                                Debug.LogError($"[HOTBAR] PLACE rejected slot={slot} skill={skillGcClass} reason={passiveRuntimeReason ?? "unsupported-passive-runtime"} persistenceMutation=False");
                                return;
                            }
                            List<HotbarSlotEntry> previousHotbarSlots = savedChar.hotbarSlots
                                .Select(entry => new HotbarSlotEntry { slot = entry.slot, skill = entry.skill })
                                .ToList();
                            Dictionary<uint, string> previousManipulatorMap = new Dictionary<uint, string>(_playerManipMap[connKey]);
                            string displacedSkill = null;
                            if (_playerManipMap[connKey].ContainsKey(slot))
                            {
                                string existing = _playerManipMap[connKey][slot];
                                if (!string.Equals(existing, skillGcClass, StringComparison.OrdinalIgnoreCase))
                                    displacedSkill = existing;
                            }
                            uint? oldSlot = FindPlayerManipulatorSlot(connKey, skillGcClass, slot);

                            if (oldSlot.HasValue) RemovePlayerManipulator(connKey, oldSlot.Value);
                            if (displacedSkill != null) RemovePlayerManipulator(connKey, slot);
                            SetPlayerManipulator(connKey, slot, skillGcClass);

                            savedChar.hotbarSlots.RemoveAll(h => h.slot == slot || string.Equals(h.skill, skillGcClass, StringComparison.OrdinalIgnoreCase));
                            if (displacedSkill != null)
                                savedChar.hotbarSlots.RemoveAll(h => string.Equals(h.skill, displacedSkill, StringComparison.OrdinalIgnoreCase));
                            savedChar.hotbarSlots.Add(new HotbarSlotEntry { slot = slot, skill = skillGcClass });
                            if (!TrySaveCharacterForConn(conn, savedChar, "hotbar-place"))
                            {
                                savedChar.hotbarSlots = previousHotbarSlots;
                                _playerManipMap[connKey] = previousManipulatorMap;
                                return;
                            }
                            Debug.LogError($"[HOTBAR] Saved: slot {slot} = '{skillGcClass}' displaced='{displacedSkill}' oldSlot={oldSlot}");

                            if (skillGcClass.IndexOf("BlingGnome", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                skillGcClass.IndexOf("SummonBling", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                BlingGnomeRuntime.Instance.SetServer(this);
                                Debug.LogError($"[HOTBAR] BlingGnome placed on tray - spawning for {conn.LoginName}");
                                BlingGnomeRuntime.Instance.EnsureGnomeForHotbar(conn,
                                    (c, d, t, b) => SendCompressedA(c, d, t, b),
                                    (c, m) => SendSystemMessage(c, m));
                            }
                            else if (displacedSkill != null &&
                                (displacedSkill.IndexOf("BlingGnome", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 displacedSkill.IndexOf("SummonBling", StringComparison.OrdinalIgnoreCase) >= 0))
                            {
                                bool stillOnBar = savedChar.hotbarSlots.Any(h =>
                                    h.skill.IndexOf("BlingGnome", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    h.skill.IndexOf("SummonBling", StringComparison.OrdinalIgnoreCase) >= 0);
                                if (!stillOnBar && BlingGnomeRuntime.Instance.HasGnome(conn.ConnId))
                                {
                                    Debug.LogError($"[HOTBAR] BlingGnome displaced from tray - despawning for {conn.LoginName}");
                                    BlingGnomeRuntime.Instance.DespawnGnome(conn,
                                        (c, d, t, b) => SendCompressedA(c, d, t, b));
                                }
                            }

                            ushort manipulatorsComponentId = 0;
                            if (_playerManipulatorsIds.TryGetValue(connKey, out ushort resolvedManipulatorsComponentId))
                                manipulatorsComponentId = resolvedManipulatorsComponentId;

                            if (manipulatorsComponentId != 0)
                            {
                                byte skillLevel = (byte)Math.Min(byte.MaxValue, Math.Max(1, savedChar.GetSkillLevel(skillGcClass)));
                                bool skillIsPassive = IsPassiveSkill(skillGcClass);

                                var hotbarAddMessage = new LEWriter();
                                hotbarAddMessage.WriteByte(0x35);
                                hotbarAddMessage.WriteUInt16(manipulatorsComponentId);
                                hotbarAddMessage.WriteByte(0x00);
                                hotbarAddMessage.WriteByte(0xFF);
                                hotbarAddMessage.WriteCString(skillGcClass.ToLowerInvariant());
                                hotbarAddMessage.WriteUInt32(slot);
                                hotbarAddMessage.WriteByte(skillLevel);
                                bool hotbarAddQueued;
                                lock (conn.SendLock)
                                {
                                    byte[] hotbarAddPrefix = hotbarAddMessage.ToArray();
                                    hotbarAddQueued = skillIsPassive || IsPassiveSkill(displacedSkill)
                                        ? QueueHotbarPassiveResponse(conn, hotbarAddPrefix, manipulatorsComponentId, savedChar)
                                        : QueueSimulationComponentUpdate(conn, manipulatorsComponentId, () => BuildHotbarResponse(conn, hotbarAddPrefix));
                                }
                                Debug.LogError($"[HOTBAR-MANIP] Queued={hotbarAddQueued} Add '{skillGcClass}' slot={slot} level={skillLevel} manipulatorsComponent=0x{manipulatorsComponentId:X4}");
                            }
                            else if (IsPassiveSkill(skillGcClass) || IsPassiveSkill(displacedSkill))
                                Debug.LogError($"[HOTBAR-MANIP] Queued=False Add '{skillGcClass}' slot={slot} reason=missing-manipulators-component");
                        }
                        else
                        {
                            Debug.LogError($"[HOTBAR] Could not resolve hash 0x{gcHash:X8} to any known skill");
                        }
                    }
                    else { while (reader.Remaining > 0) reader.ReadByte(); }
                }
                else if (subMessage == 0x21 || subMessage == 0x22 || subMessage == 0x23 || subMessage == 0x25 || subMessage == 0x26 || subMessage == 0x27 || subMessage == 0x28 || subMessage == 0x29)
                {
                    Debug.LogError($"[COMPONENT] Detected inventory/equipment operation 0x{subMessage:X2}");

                    string componentType = GetComponentType(conn.ConnId.ToString(), componentId);
                    Debug.LogError($"[COMPONENT-ROUTE] ComponentID 0x{componentId:X4} routed to: {componentType}");
                    if (componentType == "Equipment")
                    {
                        _equipment.ProcessRequest(conn, reader, componentId, subMessage);
                    }
                    else if (componentType == "UnitContainer")
                    {
                        _unitContainer.ProcessRequest(conn, reader, componentId, subMessage);
                    }
                    else
                    {
                        Debug.LogError($"[COMPONENT-ROUTE]  Unknown component type for ID 0x{componentId:X4}!");
                    }
                }
                else if (subMessage == 0x1E)
                {
                    ZoneNPC merchantNpc = TryGetZoneNpcsForConnection(conn, out List<ZoneNPC> buyZoneNpcs)
                        ? buyZoneNpcs.FirstOrDefault(npc => npc.IsMerchant && npc.MerchantId == componentId)
                        : null;
                    bool isMerchant = merchantNpc != null;

                    if (isMerchant && reader.Remaining == 6)
                    {
                        ushort buyerEntityId = reader.ReadUInt16();
                        uint itemId = reader.ReadUInt32();
                        MerchantRuntime.HandleBuyItem(conn, componentId, itemId, merchantNpc, _selectedCharacter, SendCompressedA, this, buyerEntityId, IsPlayerFree(conn.LoginName));
                    }
                }
                else if (subMessage == 0x1F)
                {
                    bool isMerchant = FindMerchantNpcByComponentId(conn, componentId) != null;

                    if (isMerchant)
                    {
                        byte[] sellPeek = reader.PeekRemaining();
                        Debug.LogError($"[MERCHANT] SELL RAW BYTES (remaining {sellPeek.Length}): {BitConverter.ToString(sellPeek)}");
                        ushort entityRef = reader.ReadUInt16();
                        uint itemId = reader.ReadUInt32();
                        Debug.LogError($"[MERCHANT]  SELL REQUEST! componentId=0x{componentId:X4}, entityRef=0x{entityRef:X4}, itemId={itemId}, remaining after read={reader.Remaining}");
                        MerchantRuntime.HandleSellItem(conn, componentId, (ushort)itemId, entityRef, _selectedCharacter, SendCompressedA, GetPlayerState(conn.ConnId.ToString()), this, 0);
                        if (reader.Remaining > 0)
                        {
                            int drained = 0;
                            while (reader.Remaining > 0) { reader.ReadByte(); drained++; }
                            Debug.LogError($"[MERCHANT] Drained {drained} leftover sell bytes");
                        }
                    }
                }
                else
                {
                    ZoneNPC trainerNpc = FindTrainerNpcByComponentId(conn, componentId);

                    if (trainerNpc != null)
                    {
                        byte[] trainerRaw = reader.PeekRemaining();
                        Debug.LogError($"[TRAINER] action=skillTrainerMessage npc='{trainerNpc.Name}' componentId=0x{componentId:X4} subMessage=0x{subMessage:X2} remaining={trainerRaw.Length} hex={BitConverter.ToString(trainerRaw)}");
                        HandleSkillTrainRequest(conn, reader, componentId, subMessage, trainerNpc);
                    }
                    else
                    {
                        string skillConnKey = conn.ConnId.ToString();
                        ushort playerSkillsCid = 0;
                        _playerSkillsComponentId.TryGetValue(skillConnKey, out playerSkillsCid);

                        if (playerSkillsCid != 0 && componentId == playerSkillsCid && subMessage == 0x39)
                        {
                            byte[] rawData = reader.PeekRemaining();
                            Debug.LogError($"[SKILL-EQUIP] 0x39 on Skills cid=0x{componentId:X4} remaining={rawData.Length} hex={BitConverter.ToString(rawData)}");

                            string skillGcClass = "";
                            byte slotByte = 0;
                            try
                            {
                                if (reader.Remaining > 0)
                                {
                                    byte refType = reader.ReadByte();
                                    if (refType == 0xFF && reader.Remaining > 0)
                                        skillGcClass = reader.ReadCString();
                                    else if (reader.Remaining >= 2)
                                    {
                                        ushort refId = reader.ReadUInt16();
                                        Debug.LogError($"[SKILL-EQUIP] entityIdRef={refId}");
                                    }
                                }
                                if (reader.Remaining > 0)
                                    slotByte = reader.ReadByte();

                                if (reader.Remaining > 0)
                                {
                                    byte entitySynchInfoFlags = reader.ReadByte();
                                    if ((entitySynchInfoFlags & 0x02) != 0 && reader.Remaining >= 4)
                                        reader.ReadUInt32();
                                }
                            }
                            catch (Exception parseEx)
                            {
                                Debug.LogError($"[SKILL-EQUIP] parse state=failed message='{parseEx.Message}'");
                                while (reader.Remaining > 0) reader.ReadByte();
                            }

                            Debug.LogError($"[SKILL-EQUIP] skill='{skillGcClass}' slot={slotByte}");

                            Debug.LogError($"[SKILL-EQUIP] state=accepted skill='{skillGcClass}' slot={slotByte} response=none source=clientAssigned");
                        }
                        else if (subMessage == 0x07 && componentId == conn.QuestManagerId)
                        {
                            uint cpHash = 0;
                            if (reader.Remaining >= 1)
                            {
                                byte tag = reader.ReadByte();
                                if (tag == 0x04 && reader.Remaining >= 4) cpHash = reader.ReadUInt32();
                                else if (tag == 0x02 && reader.Remaining >= 2) cpHash = reader.ReadUInt16();
                                else if (tag == 0x01 && reader.Remaining >= 1) cpHash = reader.ReadByte();
                            }
                            while (reader.Remaining > 0) reader.ReadByte();

                            string destZone = null;
                            string connId = conn.ConnId.ToString();
                            var playerState = QuestManager.Instance.GetPlayerState(connId);
                            if (playerState != null)
                            {
                                foreach (var cpId in playerState.UnlockedCheckpoints)
                                {
                                    if (AuthoredGameplayCatalog.ComputeDJB2Hash(cpId) == cpHash)
                                    {
                                        var cp = AuthoredGameplayCatalog.Checkpoints.FirstOrDefault(c =>
                                            c.id.Equals(cpId, StringComparison.OrdinalIgnoreCase));
                                        if (cp != null)
                                            destZone = cp.zone;
                                        else if (_checkpointZoneMap.TryGetValue(cpId, out string mz))
                                            destZone = mz;
                                        Debug.LogError($"[CP-TELEPORT] Hash 0x{cpHash:X8} -> '{cpId}' -> zone '{destZone}'");
                                        break;
                                    }
                                }
                            }

                            if (!string.IsNullOrEmpty(destZone))
                            {
                                TryFindZoneByName(destZone, out Zone zone);
                                if (zone != null)
                                {
                                    conn.PendingSpawnFixedX = zone.SpawnFixedX;
                                    conn.PendingSpawnFixedY = zone.SpawnFixedY;
                                    conn.PendingSpawnFixedZ = zone.SpawnFixedZ;
                                }
                                ChangeZone(conn, destZone, "");
                            }
                            else
                            {
                                Debug.LogError($"[CP-TELEPORT] hash=0x{cpHash:X8} state=notMatched action=rotatorFallback");
                                HandleObeliskTeleport(conn);
                            }
                        }
                        else if (subMessage == 0x0C && componentId == conn.QuestManagerId)
                        {
                            while (reader.Remaining > 0) reader.ReadByte();
                            if (!string.IsNullOrEmpty(conn.ZonePortalSource))
                            {
                                Debug.LogError($"[ZONE-PORTAL] action=teleport zone='{conn.ZonePortalSource}'");
                                TryFindZoneByName(conn.ZonePortalSource, out Zone zone);
                                if (zone != null)
                                {
                                    conn.PendingSpawnFixedX = zone.SpawnFixedX;
                                    conn.PendingSpawnFixedY = zone.SpawnFixedY;
                                    conn.PendingSpawnFixedZ = zone.SpawnFixedZ;
                                }
                                ChangeZone(conn, conn.ZonePortalSource, "");
                            }
                            else
                                Debug.LogError("[ZONE-PORTAL] state=missing source=zonePortal");
                        }
                        else
                        {
                            Debug.LogError($"[COMPONENT] sub=0x{subMessage:X2} cid=0x{componentId:X4} state=unknown");
                            int drained = 0;
                            while (reader.Remaining > 0) { reader.ReadByte(); drained++; }
                            if (drained > 0)
                                Debug.LogError($"[COMPONENT] drained={drained} reason=drainRemaining");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogError($"[COMPONENT] state=failed message='{ex.Message}'");
            }
        }

        private ZoneNPC FindZoneNpcByEntityId(RRConnection conn, uint entityId)
        {
            if (conn == null || !TryGetZoneNpcsForConnection(conn, out List<ZoneNPC> zoneNpcs))
                return null;
            return zoneNpcs.FirstOrDefault(npc => npc.Id == entityId);
        }

        private ZoneNPC FindMerchantNpcByComponentId(RRConnection conn, ushort componentId)
        {
            return TryGetZoneNpcsForConnection(conn, out var npcs)
                ? npcs.FirstOrDefault(npc => npc.IsMerchant && npc.MerchantId == componentId) : null;
        }

        private ZoneNPC FindTrainerNpcByComponentId(RRConnection conn, ushort componentId)
        {
            return TryGetZoneNpcsForConnection(conn, out var npcs)
                ? npcs.FirstOrDefault(npc => npc.IsTrainer && npc.TrainerId == componentId) : null;
        }

        private void HandleMonsterStateMachineUpdate(RRConnection conn, LEReader reader, ushort componentId)
        {
            if (reader.Remaining < 1) return;
            var monster = ResolveMonsterForConnectionComponent(conn, componentId);
            int componentOffset = CombatRuntime.Instance.GetComponentOffset(componentId);
            if (monster == null || componentOffset < 0)
                return;
            if (VerbosePacketLogging) Debug.LogError($"[MONSTER-SM-RAW] cid={componentId} offset={componentOffset} remaining={reader.Remaining} hex={BitConverter.ToString(reader.PeekRemaining())}");

            ushort messageType = 0xFFFF;
            ushort scope = 0xFFFF;
            ushort target = 0;
            uint value = 0;
            byte flags = 0;

            if (componentOffset == 2)
            {
                flags = reader.ReadByte();
                if ((flags & 0x02) != 0 && reader.Remaining >= 2)
                    messageType = reader.ReadUInt16();
                if ((flags & 0x04) != 0 && reader.Remaining >= 2)
                    scope = reader.ReadUInt16();
                if ((flags & 0x08) != 0 && reader.Remaining >= 2)
                    target = reader.ReadUInt16();
                if ((flags & 0x20) != 0 && reader.Remaining >= 4)
                    value = reader.ReadUInt32();
                if ((flags & 0x10) != 0 && reader.Remaining >= 2)
                {
                    ushort extraWordCount = reader.ReadUInt16();
                    for (int wordIndex = 0; wordIndex < extraWordCount && reader.Remaining >= 2; wordIndex++)
                        reader.ReadUInt16();
                }
            }
            else if (componentOffset == 1)
            {
                flags = reader.ReadByte();
            }
            else
            {
                flags = reader.ReadByte();
            }

            uint entitySynchInfoHP = 0;
            bool hasEntitySynchInfoHP = false;
            if (reader.Remaining >= 1)
            {
                byte entitySynchInfoFlags = reader.ReadByte();
                if (entitySynchInfoFlags != 0 && (entitySynchInfoFlags & 0x02) != 0 && reader.Remaining >= 4)
                {
                    entitySynchInfoHP = reader.ReadUInt32();
                    hasEntitySynchInfoHP = true;
                }
            }

            string messageName = messageType switch
            {
                0 => "Halt",
                1 => "GoToPrevious",
                2 => "Go",
                3 => "Arrive",
                4 => "CheckDest",
                5 => "Wait/LeaveCombat",
                6 => "Timer",
                7 => "ReturnHome",
                8 => "CombatTick",
                9 => "AGGRO",
                10 => "SecondaryTarget",
                11 => "Forget",
                12 => "Fidget/GOAGGRO",
                13 => "CombatAck/ServerAggro",
                0x925 => "DEAD (0x925)",
                0x9D5 => "DEAD (0x9D5)",
                _ => $"Unknown(0x{messageType:X4})"
            };

            string hpStr = hasEntitySynchInfoHP ? $" HP={entitySynchInfoHP}({entitySynchInfoHP / 256})" : "";
            if (VerbosePacketLogging) Debug.LogError($"[MONSTER-SM] cid={componentId} offset={componentOffset} flags=0x{flags:X2} message={messageType}({messageName}) scope={scope} target={target} value={value}{hpStr}");

            if (hasEntitySynchInfoHP)
            {
                uint clientHPWire = entitySynchInfoHP;
                CombatRuntime.Instance.ObserveClientMonsterHP(monster, clientHPWire, "MONSTER-SM-HP-0x64");
            }

            if (messageType == 0x9D5 || messageType == 0x925)
            {
                Debug.LogError($"[MONSTER-DEATH] entity={monster.EntityId} message=0x{messageType:X4} reporter={conn?.ConnId} serverAlive={monster.IsAlive} serverHPWire={CombatRuntime.Instance.PeekMonsterCurrentHPWire(monster)} finalized={_finalizedMonsterKills.Contains(monster.EntityId)} authority=server-simulation");
                return;
            }

            if (messageType == 9)
            {
                if (VerbosePacketLogging) Debug.LogError($"[MONSTER-SM] {monster.Name} AGGRO! value={value} target={target}");
                uint targetId = target != 0 ? target : (uint)(conn.Avatar?.Id ?? 0);
                if (targetId != 0)
                {
                    CombatRuntime.Instance.EngageMonsterFromClientAction(monster, targetId);
                }
            }
            else if (messageType == 13)
            {
                if (VerbosePacketLogging) Debug.LogError($"[MONSTER-SM] CombatAck value={value} target={target}");
                monster.State = MonsterState.Combat;
                if (target != 0) monster.TargetId = target;
                string instanceKey = !string.IsNullOrWhiteSpace(monster.InstanceKey) ? monster.InstanceKey : monster.ZoneName;
                uint roomSeed = CombatRuntime.Instance.GetRoomSeedForInstance(instanceKey);
                bool ready = CombatRuntime.Instance.TryGetRoomRuntime(instanceKey, out var runtime) && runtime.Initialized;
                Debug.LogError($"[RNG-SEED] Skipped CombatAck reseed for {monster.Name}#{monster.EntityId} target={target} instance='{instanceKey}' current=0x{roomSeed:X8} ready={ready}");
                try { ApplyMonsterDebuffs(conn, monster); } catch (Exception ex) { Debug.LogError($"[DEBUFF] state=failed message='{ex.Message}'"); }
            }
            else if (messageType == 10)
            {
                monster.State = MonsterState.Combat;
                if (target != 0) monster.TargetId = target;
                try { ApplyMonsterDebuffs(conn, monster); } catch (Exception ex) { Debug.LogError($"[DEBUFF] state=failed message='{ex.Message}'"); }
            }
            else if (messageType == 8)
            {
                try { ApplyMonsterDebuffs(conn, monster); } catch (Exception ex) { Debug.LogError($"[DEBUFF] state=failed message='{ex.Message}'"); }
            }
            else if (messageType == 12)
            {
                if (monster.TargetId == 0 && conn.Avatar != null)
                    monster.TargetId = (uint)conn.Avatar.Id;
                monster.State = MonsterState.Combat;
            }

        }


        public void SendDespawnEntity(RRConnection conn, ushort entityId)
        {
            var writer = new LEWriter();
            writer.WriteByte(0x07);
            writer.WriteByte(0x05);
            writer.WriteUInt16(entityId);
            writer.WriteByte(0x06);
            SendToClient(conn, writer.ToArray());
            Debug.LogError($"[DESPAWN] Sent despawn for entity {entityId}");
        }



        private void SendClientControlReset(RRConnection conn, ushort componentId)
        {
            Debug.LogError($"[CONTROL] SendClientControlReset componentId=0x{componentId:X4}");

            conn.MessageQueue.EnqueueDeferred(() => BuildClientControlReset(conn, componentId), componentId: componentId, role: ClientEntityMessageRole.OwnerClientControlReset);
            ClearPendingClientControlReset(conn, componentId);
            Debug.LogError($"[CONTROL] Queued client control reset");
        }

        private byte[] BuildClientControlReset(RRConnection conn, ushort componentId)
        {
            if (conn == null || !conn.IsConnected || componentId == 0)
                return Array.Empty<byte>();

            uint playerEntityId = conn.Avatar != null && conn.Avatar.Id > 0
                ? (uint)conn.Avatar.Id
                : 0u;
            bool currentPlayerBehaviorAction = HasCurrentPlayerBehaviorAction(conn, playerEntityId);
            bool pendingPlayerActionResponse = HasPendingPlayerActionResponseAheadOfControlReset(conn);
            if (currentPlayerBehaviorAction || pendingPlayerActionResponse)
            {
                Debug.LogError($"[CONTROL] Dropped client control reset componentId=0x{componentId:X4} reason=action-admitted currentPlayerBehaviorAction={currentPlayerBehaviorAction} pendingPlayerActionResponse={pendingPlayerActionResponse} sourceFunction=UnitBehavior::onActionStopped@0x005205E0->UnitBehavior::FollowClient@0x005202F0");
                return Array.Empty<byte>();
            }

            var controlResetMessage = new LEWriter();
            if (!WriteClientControlUpdate(conn, controlResetMessage, componentId, false) ||
                !WriteClientControlUpdate(conn, controlResetMessage, componentId, true))
            {
                Debug.LogError($"[CONTROL] Dropped client control reset componentId=0x{componentId:X4}");
                ScheduleClientControlResetRetry(conn, componentId, "write-blocked");
                return Array.Empty<byte>();
            }

            Debug.LogError($"[CONTROL] Built client control reset componentId=0x{componentId:X4} writerTick={_combatTick}");
            return controlResetMessage.ToArray();
        }

        private void ScheduleClientControlResetRetry(RRConnection conn, ushort componentId, string reason)
        {
            if (conn == null || componentId == 0 || !conn.IsConnected) return;
            conn.PendingClientControlReset = true;
            conn.PendingClientControlResetComponentId = componentId;
            conn.PendingClientControlResetAttempts = (byte)Math.Min(255, conn.PendingClientControlResetAttempts + 1);
            uint delayTicks = conn.PendingClientControlResetAttempts <= 3 ? 3u : conn.PendingClientControlResetAttempts <= 10 ? 8u : 30u;
            ulong nextTick = (ulong)_combatTick + delayTicks;
            conn.PendingClientControlResetNextAttemptTick = nextTick >= uint.MaxValue ? uint.MaxValue : (uint)nextTick;
            Debug.LogError($"[CONTROL] Scheduled client control reset retry componentId=0x{componentId:X4} attempt={conn.PendingClientControlResetAttempts} reason={reason} delayTicks={delayTicks} nextTick={conn.PendingClientControlResetNextAttemptTick}");
        }

        private void ClearPendingClientControlReset(RRConnection conn, ushort componentId)
        {
            if (conn == null || !conn.PendingClientControlReset) return;
            if (componentId != 0 && conn.PendingClientControlResetComponentId != componentId) return;
            conn.PendingClientControlReset = false;
            conn.PendingClientControlResetComponentId = 0;
            conn.PendingClientControlResetNextAttemptTick = 0;
            conn.PendingClientControlResetAttempts = 0;
        }

        private void FlushPendingClientControlResets()
        {
            foreach (var conn in GetConnectionInsertionOrderSnapshot())
            {
                if (conn == null || !conn.PendingClientControlReset) continue;
                if (!conn.IsConnected)
                {
                    ClearPendingClientControlReset(conn, 0);
                    continue;
                }
                if (_combatTick < conn.PendingClientControlResetNextAttemptTick) continue;
                ushort componentId = conn.PendingClientControlResetComponentId;
                if (componentId == 0)
                {
                    ClearPendingClientControlReset(conn, 0);
                    continue;
                }
                Debug.LogError($"[CONTROL] Retrying pending client control reset componentId=0x{componentId:X4} attempt={conn.PendingClientControlResetAttempts}");
                SendClientControlReset(conn, componentId);
            }
        }

        private bool WriteClientControlUpdate(RRConnection conn, LEWriter writer, ushort componentId, bool followClient)
        {
            return WriteClientControlUpdate(conn, writer, componentId, followClient, "CLIENT-CONTROL", null);
        }

        private bool WriteClientControlUpdate(RRConnection conn, LEWriter writer, ushort componentId, bool followClient, string packetName, uint? forcedHPWire)
        {
            writer.WriteByte(0x35);
            writer.WriteUInt16(componentId);
            writer.WriteByte(0x64);
            writer.WriteByte(followClient ? (byte)0x01 : (byte)0x00);
            if (forcedHPWire.HasValue)
            {
                // Death is sent during damage resolution, before the completed validation tick advances.
                uint damageTick = CombatRuntime.Instance.CombatTick;
                uint avatarEntityId = conn?.Avatar != null ? (uint)conn.Avatar.Id : 0u;
                var decision = EntitySynchInfoDecision.HP(EntitySynchInfoOwner.Avatar, forcedHPWire.Value, packetName,
                    avatarEntityId, componentId, 0x64, $"forced-player-hp; damageTick={damageTick}", damageTick,
                    conn?.RuntimeInstanceKey, damageTick, hpMutationSource: packetName);
                return TryWriteResolvedEntitySynchInfo(writer, componentId, 0x64, EntitySynchInfoContext.ControlAck, packetName, decision);
            }
            return TryWriteEntitySynchForComponent(conn, writer, componentId, 0x64, EntitySynchInfoContext.ControlAck, packetName);
        }



        private bool HandleNPCClick(RRConnection conn, ushort componentId, ushort targetEntityID, byte responseId, byte sessionID)
        {
            Debug.LogError($"[NPC] ");
            Debug.LogError($"[NPC] Activate target=0x{targetEntityID:X4} responseId={responseId} sessionID={sessionID}");
            conn.SessionID = sessionID;

            bool matchedReflectedTarget = false;
            bool hasActivateTargetPosition = false;
            int activateTargetFixedX = 0;
            int activateTargetFixedY = 0;
            int activateFollowConnId = 0;
            ushort activateMovingEntityId = 0;
            if (TryGetZoneNpcsForConnection(conn, out var npcs))
            {
                var npc = npcs.FirstOrDefault(n => n.Id == targetEntityID);
                if (npc != null)
                {
                    matchedReflectedTarget = true;
                    if (npc.HasFixedPosition)
                    {
                        hasActivateTargetPosition = true;
                        activateTargetFixedX = npc.PosFixedX;
                        activateTargetFixedY = npc.PosFixedY;
                    }
                    conn.CurrentDialogNpcId = npc.GCClass;
                    if (npc.IsPosseMagnate)
                    {
                        SendSystemMessage(conn, "Open the Posse tab in your menu, or type /posse create <name> to start a posse (level 15+, 1,000,000 gold). Type /posse help for the full list of commands.");
                        Debug.LogError($"[POSSE] Player clicked PosseMagnate {npc.GCClass} - chat hint sent");
                    }
                    Debug.LogError($"[NPC]  Set CurrentDialogNpcId = {conn.CurrentDialogNpcId}");
                    Debug.LogError($"[NPC] Activate movement target=0x{targetEntityID:X4} fixed=({activateTargetFixedX},{activateTargetFixedY}) available={hasActivateTargetPosition}");
                }
            }

            if (!matchedReflectedTarget)
            {
                var targetConn = ResolveAvatarTargetOwnerForClient(conn, targetEntityID, out _);
                if (targetConn != null && targetConn != conn && targetConn.IsSpawned)
                {
                    matchedReflectedTarget = true;
                    hasActivateTargetPosition = true;
                    activateTargetFixedX = targetConn.PlayerPosFixedX;
                    activateTargetFixedY = targetConn.PlayerPosFixedY;
                    activateFollowConnId = targetConn.ConnId;
                    Debug.LogError($"[NPC] Activate player movement target=0x{targetEntityID:X4} owner={targetConn.LoginName} fixed=({activateTargetFixedX},{activateTargetFixedY})");
                }
            }

            if (!matchedReflectedTarget && BlingGnomeRuntime.Instance.TryResolveGnomeTargetPositionFixed(conn, targetEntityID, out int gnomeTargetFixedX, out int gnomeTargetFixedY, out _))
            {
                matchedReflectedTarget = true;
                hasActivateTargetPosition = true;
                activateTargetFixedX = gnomeTargetFixedX;
                activateTargetFixedY = gnomeTargetFixedY;
                activateMovingEntityId = targetEntityID;
                Debug.LogError($"[NPC] Activate Bling gnome movement target=0x{targetEntityID:X4} fixed=({activateTargetFixedX},{activateTargetFixedY})");
            }

            if (matchedReflectedTarget && hasActivateTargetPosition)
                StartActivateMoving(conn, targetEntityID, activateTargetFixedX, activateTargetFixedY, ACTIVATE_UNIT_TARGET_RADIUS_FIXED, activateFollowConnId, activateMovingEntityId);

            QueueTargetActionAck(conn, componentId, targetEntityID, responseId, sessionID, "NPC");
            Debug.LogError($"[NPC]  Queued activate response for scheduled CEM block");

            if (BlingGnomeRuntime.Instance.HasGnome(conn.ConnId))
            {
                uint gnomeEntityId = BlingGnomeRuntime.Instance.GetGnomeEntityId(conn.ConnId);
                if (targetEntityID == gnomeEntityId)
                {
                    Debug.LogError("[NPC] blingGnome clicked");
                    Debug.LogError("[NPC] blingGnome greetingSound=120 asset=Bling_Gnomes_Summon_01-04");
                }
            }
            return false;
        }

        private bool IsKnownTargetActionEntity(RRConnection conn, ushort targetEntityID)
        {
            if (conn == null || targetEntityID == 0) return false;
            if (TryGetZoneNpcsForConnection(conn, out var npcs) && npcs.Any(n => n.Id == targetEntityID)) return true;
            if (ResolveAvatarTargetOwnerForClient(conn, targetEntityID, out _) != null) return true;
            if (Combat.CombatRuntime.Instance.IsKnownMonsterTarget(targetEntityID, GetInstanceZoneKey(conn))) return true;
            if (BlingGnomeRuntime.Instance.TryResolveGnomeTargetPositionFixed(conn, targetEntityID, out _, out _, out _)) return true;
            if (_portalEntities.ContainsKey(targetEntityID)) return true;
            if (_chestEntities.ContainsKey(targetEntityID)) return true;
            if (_checkpointEntities.ContainsKey(targetEntityID)) return true;
            if (_droppedItems.ContainsKey(targetEntityID)) return true;
            return WorldEntitySpawner.Instance != null && WorldEntitySpawner.Instance.TryGetEntity(targetEntityID, out _);
        }

        private bool QueueTargetActionAck(RRConnection conn, ushort componentId, ushort targetEntityId, byte responseId, byte sessionId, string tag)
        {
            if (!QueueActivationResponse(conn, componentId, targetEntityId, responseId, sessionId, WritePlayerEntitySynch))
                return false;
            Debug.LogError($"[{tag}] Queued reflected target action ack in scheduled CEM block target=0x{targetEntityId:X4} session={sessionId}");
            return true;
        }

        internal static bool QueueActivationResponse(RRConnection conn, ushort componentId, ushort targetEntityId,
            byte responseId, byte sessionId, Func<RRConnection, LEWriter, bool> writeSynch)
        {
            // Damage and regeneration may still run between the request and its outgoing frame.
            return QueueSimulationComponentUpdate(conn, componentId,
                () => BuildActivationResponse(conn, componentId, targetEntityId, responseId, sessionId, writeSynch));
        }

        private static byte[] BuildActivationResponse(RRConnection conn, ushort componentId, ushort targetEntityId,
            byte responseId, byte sessionId, Func<RRConnection, LEWriter, bool> writeSynch)
        {
            var writer = new LEWriter();
            writer.WriteByte(0x35);
            writer.WriteUInt16(componentId);
            writer.WriteByte(0x01);
            writer.WriteByte(responseId);
            writer.WriteByte(0x06);
            writer.WriteByte(sessionId);
            writer.WriteUInt16(targetEntityId);
            return writeSynch(conn, writer) ? writer.ToArray() : Array.Empty<byte>();
        }

        private bool TrackPendingPortalActivation(RRConnection conn, ushort componentId, ushort targetEntityId, byte responseId, byte sessionId, ZonePortal portal)
        {
            if (conn == null || portal == null)
                return false;
            if (!TryResolveWorldEntityActivationTargetRadiusFixed(portal.GCType, out int targetRadiusFixed))
                throw new InvalidDataException($"Portal activation bounds are unavailable for '{portal.GCType}'");
            if (conn.UseTargetMovingActive)
                CancelUseTargetMoving(conn, "portal-retarget", false);
            if (!StartActivateMoving(conn, targetEntityId, portal.PosFixedX, portal.PosFixedY, targetRadiusFixed))
                return false;
            conn.PendingPortalComponentId = componentId;
            conn.PendingPortalTargetEntityId = targetEntityId;
            conn.PendingPortalResponseId = responseId;
            conn.PendingPortalSessionId = sessionId;
            conn.PendingPortalTargetFixedX = portal.PosFixedX;
            conn.PendingPortalTargetFixedY = portal.PosFixedY;

            Debug.LogError($"[PORTAL] Pending activation target=0x{targetEntityId:X4} posFixed=({portal.PosFixedX},{portal.PosFixedY}) rangeFixed={conn.UseTargetMovingActivateRangeFixed}");
            return true;
        }

        private void CheckPendingPortalActivation(RRConnection conn)
        {
            if (conn == null || conn.PendingPortalTargetEntityId == 0)
                return;
            if (conn.UseTargetMovingActive && conn.UseTargetMovingActivate
                && conn.UseTargetMovingActivateTargetId == conn.PendingPortalTargetEntityId)
                return;

            if (!IsPendingPortalReached(conn))
                return;

            ActivatePendingPortal(conn);
        }

        private bool IsPortalActivationReached(RRConnection conn, ZonePortal portal)
        {
            if (conn == null || portal == null)
                return false;
            if (!TryResolveWorldEntityActivationTargetRadiusFixed(portal.GCType, out int targetRadiusFixed))
                return false;
            ResolveAuthoritativePlayerPositionFixed(conn, out int playerFixedX, out int playerFixedY, out _);
            return EvaluateActivationRangeFixed(playerFixedX, playerFixedY, portal.PosFixedX, portal.PosFixedY,
                ResolveActivationRangeFixed(targetRadiusFixed), out _, out _);
        }

        private bool IsPendingPortalReached(RRConnection conn)
        {
            return conn != null && _portalEntities.TryGetValue(conn.PendingPortalTargetEntityId, out ZonePortal portal)
                && IsPortalActivationReached(conn, portal);
        }

        private void ActivatePendingPortal(RRConnection conn)
        {
            ushort componentId = conn.PendingPortalComponentId;
            ushort targetEntityId = conn.PendingPortalTargetEntityId;
            byte responseId = conn.PendingPortalResponseId;
            byte sessionId = conn.PendingPortalSessionId;

            ClearPendingPortalActivation(conn);

            if (!_portalEntities.TryGetValue(targetEntityId, out var portal))
            {
                Debug.LogError($"[PORTAL] Pending activation target=0x{targetEntityId:X4} state=missing");
                return;
            }

            Debug.LogError($"[PORTAL] Pending activation reached target=0x{targetEntityId:X4} playerFixed=({conn.PlayerPosFixedX},{conn.PlayerPosFixedY})");
            HandlePortalActivation(conn, componentId, targetEntityId, responseId, sessionId, portal);
        }

        private static void ClearPendingPortalActivation(RRConnection conn)
        {
            if (conn == null)
                return;

            conn.PendingPortalComponentId = 0;
            conn.PendingPortalTargetEntityId = 0;
            conn.PendingPortalResponseId = 0;
            conn.PendingPortalSessionId = 0;
            conn.PendingPortalTargetFixedX = 0;
            conn.PendingPortalTargetFixedY = 0;
        }
    }
}
