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
using DungeonRunners.Gameplay;
using DungeonRunners.Database;
using DungeonRunners.Engine.Playables;
using DungeonRunners.Combat;
using DungeonRunners.Networking.EntitySynchInfo;
using DungeonRunners.Infrastructure;

namespace DungeonRunners.Networking;

public partial class GameServer
{
    private void FlushPendingPlayerUseTargetActionInputs(uint writerTick)
    {
        if (_pendingPlayerUseTargetActionInputs.Count == 0)
            return;

        var pending = new List<PendingPlayerUseTargetActionInput>(_pendingPlayerUseTargetActionInputs.Count);
        pending.AddRange(_pendingPlayerUseTargetActionInputs);
        _pendingPlayerUseTargetActionInputs.Clear();
        foreach (PendingPlayerUseTargetActionInput input in pending)
        {
            if (!_connections.TryGetValue(input.ConnId, out RRConnection conn)
                || conn == null
                || !conn.IsConnected
                || !conn.IsSpawned)
            {
                Debug.LogError($"[PLAYER-ACTION-FLUSH-SKIP] action=UseTarget conn={input.ConnId} target={input.TargetId} monster={input.MonsterEntityId} receivedTick={input.ReceivedTick} writerTick={writerTick} reason=connection-unavailable");
                continue;
            }

            if (!IsPendingPlayerUseTargetInputAdmissionCurrent(input, conn))
            {
                Debug.LogError($"[PLAYER-ACTION-FLUSH-SKIP] action=UseTarget conn={input.ConnId} target={input.TargetId} monster={input.MonsterEntityId} admissionSequence={input.AdmissionSequence} instance='{input.InstanceKey}' receivedTick={input.ReceivedTick} writerTick={writerTick} reason=stale-instance");
                continue;
            }

            if (input.ResponseQueued)
            {
                _pendingPlayerUseTargetActionInputs.Add(input);
                continue;
            }
            if (input.RejectionReason != null)
            {
                SendUseTargetActionFailure(conn, input.ComponentId, input.ResponseId, input.RejectionReason, instanceKey: input.InstanceKey);
                continue;
            }

            Combat.Monster monster = CombatRuntime.Instance.GetMonster(input.MonsterEntityId);
            RRConnection targetPlayer = input.TargetPlayerConnId != 0 && _connections.TryGetValue(input.TargetPlayerConnId, out RRConnection resolvedTargetPlayer)
                ? resolvedTargetPlayer
                : null;
            bool monsterAvailable = monster != null && monster.IsAlive && CombatRuntime.Instance.PeekMonsterCurrentHPWire(monster) != 0;
            bool playerAvailable = targetPlayer != null && IsPvpActionTargetAvailable(conn, targetPlayer, input.UseFlags);
            bool gnomeAvailable = input.GnomeEntityId != 0 && IsBlingGnomeSkillTargetAvailable(conn, input.UseFlags, input.TargetId);
            if (!monsterAvailable && !playerAvailable && !gnomeAvailable)
            {
                RejectUnavailablePlayerUseTargetAction(conn, input, monster, writerTick, "scheduled-target-unavailable");
                continue;
            }

            try
            {
                if (!QueuePlayerUseTargetActionResponse(conn, input, monster, targetPlayer))
                {
                    Debug.LogError($"[PLAYER-ACTION-FLUSH-SKIP] action=UseTarget conn={input.ConnId} target={input.TargetId} monster={input.MonsterEntityId} receivedTick={input.ReceivedTick} writerTick={writerTick} reason=response-unavailable");
                    continue;
                }
                PendingPlayerUseTargetActionInput queuedInput = input;
                queuedInput.ResponseQueued = true;
                _pendingPlayerUseTargetActionInputs.Add(queuedInput);
                Debug.LogError($"[PLAYER-ACTION-FLUSH] action=UseTarget conn={input.ConnId} component={input.ComponentId} responseId={input.ResponseId} manip={input.ManipulatorId} flags={input.UseFlags} target={input.TargetId} monster={input.MonsterEntityId} receivedTick={input.ReceivedTick} queueTick={writerTick} phase=client-entity-packet-queued");
            }
            catch (Exception ex)
            {
                Debug.LogError($"[PLAYER-ACTION-FLUSH-ERROR] action=UseTarget conn={input.ConnId} target={input.TargetId} monster={input.MonsterEntityId} receivedTick={input.ReceivedTick} writerTick={writerTick} error={ex.Message}\n{ex.StackTrace}");
            }
        }
    }

    private void RewriteUnavailablePendingPlayerUseTargetActionMessages(
        RRConnection conn,
        List<byte[]> messages,
        uint packetWriterTick)
    {
        if (conn == null || messages == null || _pendingPlayerUseTargetActionInputs.Count == 0)
            return;

        for (int inputIndex = _pendingPlayerUseTargetActionInputs.Count - 1; inputIndex >= 0; inputIndex--)
        {
            PendingPlayerUseTargetActionInput input = _pendingPlayerUseTargetActionInputs[inputIndex];
            if (input.ConnId != conn.ConnId || !input.ResponseQueued || input.PacketSent)
                continue;

            int messageIndex = -1;
            for (int candidateIndex = 0; candidateIndex < messages.Count; candidateIndex++)
            {
                if (!ActionResponse.MatchesTarget(messages[candidateIndex], input.ComponentId, input.ResponseId,
                        input.ManipulatorId, input.UseFlags, input.TargetId))
                    continue;
                messageIndex = candidateIndex;
                break;
            }
            if (messageIndex < 0)
            {
                if (!IsPendingPlayerUseTargetInputAdmissionCurrent(input, conn))
                    _pendingPlayerUseTargetActionInputs.RemoveAt(inputIndex);
                continue;
            }

            if (!IsPendingPlayerUseTargetInputAdmissionCurrent(input, conn))
            {
                messages.RemoveAt(messageIndex);
                _pendingPlayerUseTargetActionInputs.RemoveAt(inputIndex);
                Debug.LogError($"[PLAYER-ACTION-PACKET-REJECT] action=UseTarget conn={input.ConnId} component={input.ComponentId} responseId={input.ResponseId} target={input.TargetId} admissionSequence={input.AdmissionSequence} reason=stale-instance");
                continue;
            }

            Combat.Monster monster = CombatRuntime.Instance.GetMonster(input.MonsterEntityId);
            RRConnection targetPlayer = input.TargetPlayerConnId != 0 && _connections.TryGetValue(input.TargetPlayerConnId, out RRConnection resolvedTargetPlayer)
                ? resolvedTargetPlayer
                : null;
            if ((monster != null && monster.IsAlive && CombatRuntime.Instance.PeekMonsterCurrentHPWire(monster) != 0)
                || (targetPlayer != null && IsPvpActionTargetAvailable(conn, targetPlayer, input.UseFlags))
                || (input.GnomeEntityId != 0 && IsBlingGnomeSkillTargetAvailable(conn, input.UseFlags, input.TargetId)))
                continue;

            if (input.TargetPlayerConnId == 0 && input.GnomeEntityId == 0 && UsesNativeMonsterTargetRejection(conn, input.UseFlags))
                continue;

            bool failureBuilt = TryBuildUseTargetActionFailure(
                conn,
                input.ComponentId,
                input.ResponseId,
                out byte[] actionFailureMessage);
            if (failureBuilt)
                messages[messageIndex] = actionFailureMessage;
            else
                messages.RemoveAt(messageIndex);
            _pendingPlayerUseTargetActionInputs.RemoveAt(inputIndex);
            RejectUnavailablePlayerUseTargetAction(conn, input, monster, packetWriterTick, "target-unavailable", failureBuilt);
            Debug.LogError($"[PLAYER-ACTION-PACKET-REJECT] action=UseTarget conn={input.ConnId} component={input.ComponentId} responseId={input.ResponseId} manip={input.ManipulatorId} target={input.TargetId} monster={input.MonsterEntityId} admissionSequence={input.AdmissionSequence} receivedTick={input.ReceivedTick} packetWriterTick={packetWriterTick} actionFailureBuilt={failureBuilt} reason=target-unavailable phase=client-entity-flush");
        }
    }

    private void MarkPendingPlayerUseTargetActionPacketsFlushed(
        RRConnection conn,
        IReadOnlyList<byte[]> messages,
        uint packetWriterTick,
        uint simulationApplyTick)
    {
        if (conn == null || messages == null || messages.Count == 0 || _pendingPlayerUseTargetActionInputs.Count == 0)
            return;

        ulong unitFollowClientOrdinal = conn.UnitFollowClientReceivedOrdinal;
        ushort unitBehaviorId = conn.UnitBehaviorId <= ushort.MaxValue
            ? (ushort)conn.UnitBehaviorId
            : (ushort)0;
        for (int messageIndex = 0; messageIndex < messages.Count; messageIndex++)
        {
            byte[] message = messages[messageIndex];
            for (int inputIndex = 0; inputIndex < _pendingPlayerUseTargetActionInputs.Count; inputIndex++)
            {
                PendingPlayerUseTargetActionInput input = _pendingPlayerUseTargetActionInputs[inputIndex];
                if (input.ConnId != conn.ConnId
                    || !input.ResponseQueued
                    || input.PacketSent
                    || !ActionResponse.MatchesTarget(message, input.ComponentId, input.ResponseId,
                        input.ManipulatorId, input.UseFlags, input.TargetId))
                    continue;
                input.PacketSent = true;
                input.PacketWriterTick = packetWriterTick;
                input.SimulationApplyTick = simulationApplyTick;
                input.WireMessageIndex = messageIndex;
                input.UnitFollowClientWaitThroughOrdinal = unitFollowClientOrdinal;
                _pendingPlayerUseTargetActionInputs[inputIndex] = input;
                Debug.LogError($"[PLAYER-ACTION-PACKET] action=UseTarget conn={input.ConnId} component={input.ComponentId} manip={input.ManipulatorId} target={input.TargetId} packetWriterTick={packetWriterTick} simulationApplyTick={simulationApplyTick} messageIndex={messageIndex} unitFollowClientWaitThroughOrdinal={unitFollowClientOrdinal} phase=client-entity-flush");
                break;
            }
            if (unitBehaviorId != 0)
                unitFollowClientOrdinal = checked(unitFollowClientOrdinal + (ulong)MessageQueue.CountUnitMoverRecords(message, unitBehaviorId));
        }
    }

    private bool PrepareTargetInteraction(RRConnection conn, byte actionType, ushort componentId, ushort targetId)
    {
        if (!conn.HasActiveUseTarget || actionType is 0x50 or 0x51)
            return false;

        // A nearby pickup can be acknowledged while the final weapon frames
        // still own the mover. Interrupting them sends an extra control reset.
        if (actionType == 0x06 && componentId == conn.UnitBehaviorId
            && _droppedItems.TryGetValue(targetId, out var item)
            && !_pendingDroppedItemExpirations.Contains(targetId)
            && DroppedItemMatchesConnection(conn, item)
            && IsWithinActivationRangeFixed(conn, item.PosFixedX, item.PosFixedY,
                ACTIVATE_ITEM_TARGET_RADIUS_FIXED, out _, out _))
        {
            if (conn.ActiveUseTargetStartedWeaponUse)
                return true;

            // Keep approaching until the pickup response reaches the simulation.
            if (conn.UseTargetMovingActive && conn.UseTargetMovingMoverStarted)
                return true;
        }

        ClearUseTargetAndReleaseControl(conn, $"ACTION-0x{actionType:X2}", componentId);
        return false;
    }

    private static void MarkPendingPlayerActivateActionPacketFlushed(
        RRConnection conn,
        List<byte[]> messages,
        uint packetWriterTick)
    {
        if (conn == null
            || messages == null
            || messages.Count == 0
            || !conn.UseTargetMovingActive
            || !conn.UseTargetMovingActivate
            || conn.UseTargetMovingActivateTargetId == 0
            || conn.UnitBehaviorId == 0
            || conn.UnitBehaviorId > ushort.MaxValue)
            return;

        ushort unitBehaviorId = (ushort)conn.UnitBehaviorId;
        ushort targetEntityId = conn.UseTargetMovingActivateTargetId;
        // With a canonical viewer only its accepted movement advances the ordinal.
        // Owner acknowledgements can repeat those records or carry an old generation.
        for (int messageIndex = 0; messageIndex < messages.Count; messageIndex++)
        {
            if (!ActionResponse.MatchesActivation(messages[messageIndex], unitBehaviorId, targetEntityId))
                continue;

            AdmitPlayerActivateAction(conn, packetWriterTick, messageIndex, conn.UnitFollowClientReceivedOrdinal);
            return;
        }
    }

    private static void AdmitPlayerActivateAction(RRConnection conn, uint packetWriterTick, int messageIndex, ulong unitFollowClientOrdinal)
    {
        conn.UseTargetMovingInputAdmitted = true;
        conn.UseTargetMovingAdmissionTick = packetWriterTick;
        conn.UseTargetMovingUnitFollowClientWaitThroughOrdinal = unitFollowClientOrdinal;
        conn.UseTargetMovingUnitFollowClientWaitActive = conn.UnitFollowClientAppliedOrdinal < unitFollowClientOrdinal;
        Debug.LogError($"[PLAYER-ACTION-PACKET] action=Activate conn={conn.ConnId} component={conn.UnitBehaviorId} target={conn.UseTargetMovingActivateTargetId} packetWriterTick={packetWriterTick} admissionTick={conn.UseTargetMovingAdmissionTick} messageIndex={messageIndex} unitFollowClientWaitThroughOrdinal={unitFollowClientOrdinal} unitFollowClientAppliedOrdinal={conn.UnitFollowClientAppliedOrdinal} waitActive={conn.UseTargetMovingUnitFollowClientWaitActive} phase=client-entity-admission sourceFunction=ClientEntityManager::processMessage@0x005DA460->Behavior::processUpdate@0x00515620");
    }

    private void MarkPendingPlayerCancelActionPacketsFlushed(
        RRConnection conn,
        IReadOnlyList<byte[]> messages,
        uint packetWriterTick,
        uint simulationApplyTick)
    {
        if (conn == null || messages == null || messages.Count == 0 || _pendingPlayerCancelActionInputs.Count == 0)
            return;

        for (int messageIndex = 0; messageIndex < messages.Count; messageIndex++)
        {
            byte[] message = messages[messageIndex];
            for (int inputIndex = 0; inputIndex < _pendingPlayerCancelActionInputs.Count; inputIndex++)
            {
                PendingPlayerCancelActionInput input = _pendingPlayerCancelActionInputs[inputIndex];
                if (input.ConnId != conn.ConnId
                    || input.PacketSent
                    || !ActionResponse.MatchesCancel(message, input.ComponentId, input.SessionId))
                    continue;
                input.PacketSent = true;
                input.PacketWriterTick = packetWriterTick;
                input.SimulationApplyTick = simulationApplyTick;
                input.MessageIndex = messageIndex;
                _pendingPlayerCancelActionInputs[inputIndex] = input;
                Debug.LogError($"[PLAYER-ACTION-PACKET] action=Cancel conn={input.ConnId} component={input.ComponentId} session={input.SessionId} receivedTick={input.ReceivedTick} packetWriterTick={packetWriterTick} simulationApplyTick={simulationApplyTick} messageIndex={messageIndex} phase=client-entity-flush");
                break;
            }
        }
    }

    private void MarkPendingPlayerUsePositionActionPacketsFlushed(
        RRConnection conn,
        IReadOnlyList<byte[]> messages,
        uint packetWriterTick,
        uint simulationApplyTick)
    {
        if (conn == null || messages == null || messages.Count == 0)
            return;
        ushort unitBehaviorId = conn.UnitBehaviorId <= ushort.MaxValue
            ? (ushort)conn.UnitBehaviorId
            : (ushort)0;
        int followClientRecords = conn.UnitFollowClientMovementSamples.Count;
        for (int messageIndex = 0; messageIndex < messages.Count; messageIndex++)
        {
            byte[] message = messages[messageIndex];
            bool matched = false;
            for (int inputIndex = 0; inputIndex < _pendingPlayerUsePositionWeaponActionInputs.Count; inputIndex++)
            {
                PendingPlayerUsePositionWeaponActionInput input = _pendingPlayerUsePositionWeaponActionInputs[inputIndex];
                if (input.ConnId != conn.ConnId
                    || input.PacketSent
                    || !ActionResponse.MatchesPosition(message, input.ComponentId, input.ResponseId,
                        input.SessionId, input.ManipulatorId, input.TargetFixedX, input.TargetFixedY, input.TargetFixedZ))
                    continue;
                input.PacketSent = true;
                input.PacketWriterTick = packetWriterTick;
                input.SimulationApplyTick = simulationApplyTick;
                input.WireMessageIndex = messageIndex;
                input.AdmissionSequence = ++_nextPlayerUsePositionAdmissionSequence;
                input.FollowClientRecordsAtAdmission = followClientRecords;
                _pendingPlayerUsePositionWeaponActionInputs[inputIndex] = input;
                matched = true;
                Debug.LogError($"[PLAYER-ACTION-PACKET] action=UsePositionWeapon conn={input.ConnId} component={input.ComponentId} responseId={input.ResponseId} session={input.SessionId} manipulator={input.ManipulatorId} packetWriterTick={packetWriterTick} simulationApplyTick={simulationApplyTick} messageIndex={messageIndex} admissionSequence={input.AdmissionSequence} followClientRecords={followClientRecords} phase=client-entity-flush sourceFunction=ClientEntityManager::processMessage@0x005DA460->Behavior::doActionLocal@0x00515130");
                break;
            }
            if (!matched)
            {
                int pendingCount = _pendingSpells.Count;
                for (int pendingIndex = 0; pendingIndex < pendingCount; pendingIndex++)
                {
                    if (!_pendingSpells.TryDequeue(out PendingSpell pending))
                        break;
                    if (!matched
                        && pending.Conn?.ConnId == conn.ConnId
                        && pending.AwaitingActionResponsePacket
                        && ActionResponse.MatchesPosition(message, pending.ComponentId, pending.ActionResponseId,
                            pending.ActionResponseSessionId, pending.UseFlags, pending.AimFixedX, pending.AimFixedY, pending.ActionAimFixedZ))
                    {
                        pending.AwaitingActionResponsePacket = false;
                        pending.ActionResponseWriterTick = packetWriterTick;
                        pending.ActionResponseSimulationApplyTick = simulationApplyTick;
                        pending.ActionResponseWireMessageIndex = messageIndex;
                        pending.ActionAdmissionSequence = ++_nextPlayerUsePositionAdmissionSequence;
                        pending.FollowClientRecordsAtAdmission = followClientRecords;
                        matched = true;
                        Debug.LogError($"[SPELL-ACTION-PACKET] action=UsePosition conn={conn.ConnId} component={pending.ComponentId} responseId={pending.ActionResponseId} session={pending.ActionResponseSessionId} slot={pending.UseFlags} receivedTick={pending.ActionReceiveTick} packetWriterTick={packetWriterTick} simulationApplyTick={simulationApplyTick} messageIndex={messageIndex} admissionSequence={pending.ActionAdmissionSequence} phase=client-entity-flush sourceFunction=ClientEntityManager::processMessage@0x005DA460->Behavior::doActionLocal@0x00515130");
                    }
                    _pendingSpells.Enqueue(pending);
                }
            }
            if (unitBehaviorId != 0)
                followClientRecords = checked(followClientRecords + MessageQueue.CountUnitMoverRecords(message, unitBehaviorId));
        }
    }

    private byte[] BuildPlayerSelfCastActionResponse(
        RRConnection conn,
        ushort componentId,
        byte responseId,
        byte sessionId,
        byte slotId)
    {
        var writer = new LEWriter();
        writer.WriteByte(0x35);
        writer.WriteUInt16(componentId);
        writer.WriteByte(0x01);
        writer.WriteByte(responseId);
        writer.WriteByte(0x52);
        writer.WriteByte(sessionId);
        writer.WriteByte(slotId);
        if (!TryWriteEntitySynchForComponent(conn, writer, componentId, 0x01, EntitySynchInfoContext.PlayerActionResponse, "PlayerActionResponse"))
            return Array.Empty<byte>();
        return writer.ToArray();
    }

    private byte[] BuildPlayerUsePositionActionResponse(
        RRConnection conn,
        ushort componentId,
        byte responseId,
        byte sessionId,
        byte manipulatorId,
        int posX,
        int posY,
        int posZ)
    {
        var writer = new LEWriter();
        writer.WriteByte(0x35);
        writer.WriteUInt16(componentId);
        writer.WriteByte(0x01);
        writer.WriteByte(responseId);
        writer.WriteByte(0x51);
        writer.WriteByte(sessionId);
        writer.WriteByte(manipulatorId);
        writer.WriteUInt32((uint)posX);
        writer.WriteUInt32((uint)posY);
        writer.WriteUInt32((uint)posZ);
        if (!TryWriteEntitySynchForComponent(conn, writer, componentId, 0x01, EntitySynchInfoContext.PlayerActionResponse, "PlayerActionResponse"))
            return Array.Empty<byte>();
        return writer.ToArray();
    }

    private void MarkPendingSelfCastActionResponsePacketsFlushed(
        RRConnection conn,
        IReadOnlyList<byte[]> messages,
        uint packetWriterTick,
        uint simulationApplyTick)
    {
        if (conn == null || messages == null || messages.Count == 0)
            return;

        lock (_pendingSelfCastActionLock)
        {
            if (_pendingSelfCastActions.Count == 0)
                return;
            bool[] consumedMessages = new bool[messages.Count];
            for (int pendingIndex = 0; pendingIndex < _pendingSelfCastActions.Count; pendingIndex++)
            {
                PendingSelfCastAction pending = _pendingSelfCastActions[pendingIndex];
                if (pending.Conn?.ConnId != conn.ConnId || !pending.AwaitingActionResponsePacket)
                    continue;
                for (int messageIndex = 0; messageIndex < messages.Count; messageIndex++)
                {
                    if (consumedMessages[messageIndex]
                        || !ActionResponse.MatchesSelfCast(
                            messages[messageIndex],
                            pending.ComponentId,
                            pending.ActionResponseId,
                            pending.ActionResponseSessionId,
                            pending.SlotId))
                        continue;
                    pending.AwaitingActionResponsePacket = false;
                    pending.ActionResponseWriterTick = packetWriterTick;
                    pending.ActionResponseSimulationApplyTick = simulationApplyTick;
                    pending.ActionResponseWireMessageIndex = messageIndex;
                    _pendingSelfCastActions[pendingIndex] = pending;
                    consumedMessages[messageIndex] = true;
                    Debug.LogError($"[SPELL-ACTION-PACKET] action=SelfCast conn={conn.ConnId} component={pending.ComponentId} responseId={pending.ActionResponseId} session={pending.ActionResponseSessionId} slot={pending.SlotId} receivedTick={pending.ActionReceiveTick} packetWriterTick={packetWriterTick} simulationApplyTick={simulationApplyTick} messageIndex={messageIndex} phase=client-entity-flush sourceFunction=ClientEntityManager::processMessage@0x005DA460->Behavior::processUpdate@0x00515620->ActiveSkill::update@0x005392F0");
                    break;
                }
            }
        }
    }
}
