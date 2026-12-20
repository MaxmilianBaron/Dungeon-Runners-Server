using System;
using System.Collections.Generic;
using DungeonRunners.Combat;

namespace DungeonRunners.Networking
{
    public partial class GameServer
    {
        private readonly ClientActionInputQueue _clientActionInputs = new();
        private Action<PendingClientActionInputBatch, uint> _applyClientActionBatch;

        private void QueuePendingClientActionInputBatch(RRConnection conn, IReadOnlyList<byte[]> messages, uint packetWriterTick, uint clientEntityUpdateSerial)
        {
            if (conn == null || messages == null || messages.Count == 0)
                return;

            List<ClientActionInput> actions = null;
            bool hasOwnerAction = false;
            for (int index = 0; index < messages.Count; index++)
            {
                if (ReadClientActionInput(conn, messages[index], index) is not { } input)
                    continue;

                (actions ??= new List<ClientActionInput>()).Add(input);
                hasOwnerAction |= input.Kind != ClientActionInputKind.Summon;
            }

            _clientActionInputs.Enqueue(new PendingClientActionInputBatch(
                conn, messages, packetWriterTick, clientEntityUpdateSerial, conn.Avatar?.Id ?? 0,
                hasOwnerAction ? ResolveConnectionInstanceKey(conn) : null, actions));
        }

        private ClientActionInput? ReadClientActionInput(RRConnection conn, byte[] message, int index)
        {
            if (message == null || message.Length < 3)
                return null;

            if (message[0] == 0x08)
            {
                // Capture the summon in the batch that actually carried its spawn message.
                uint entityId = (uint)(message[1] | message[2] << 8);
                if (CombatRuntime.Instance.IsSummonInitializationPending(entityId)
                    && _clientActionInputs.ScheduleSummon(entityId) is { } summon)
                    return new ClientActionInput(index, ClientActionInputKind.Summon, Summon: summon);

                return null;
            }

            if (message.Length < 5 || message[0] != 0x35)
                return null;

            ushort componentId = (ushort)(message[1] | message[2] << 8);
            if (componentId == 0 || componentId != conn.UnitBehaviorId)
                return null;

            switch (message[3])
            {
                case 0x03:
                    return new ClientActionInput(index, ClientActionInputKind.BehaviorCancel, componentId, message[4]);
                case 0x65 when MessageQueue.CountUnitMoverRecords(message, componentId) > 0:
                    return new ClientActionInput(index, ClientActionInputKind.Movement, componentId);
                case 0x04 when message[4] == 0x0C && message.Length >= 7 && message[5] == 0:
                    return new ClientActionInput(index, ClientActionInputKind.Stun, componentId);
                case 0x04 when message[4] == 0x11 && _groupGotoWarpMessages.Remove(message, out var warp):
                    return new ClientActionInput(index, ClientActionInputKind.GroupWarp, Warp: warp);
                case 0x01 when message.Length >= 9 && message[5] == 0x06:
                    ushort targetId = (ushort)(message[7] | message[8] << 8);
                    bool approach = conn.UseTargetMovingActive && conn.UseTargetMovingActivate
                        && conn.UseTargetMovingActivateTargetId == targetId;
                    if (targetId != 0 && (!approach || ResolveCanonicalUnitFollowClientViewer(conn) == null))
                        return new ClientActionInput(index, ClientActionInputKind.Activation, TargetId: targetId, Approach: approach);
                    break;
            }

            return null;
        }

        private bool IsPendingOwnerInputCurrent(PendingClientActionInputBatch batch)
        {
            RRConnection conn = batch.Connection;
            return _connections.TryGetValue(batch.ConnId, out RRConnection current)
                && ReferenceEquals(conn, current)
                && conn.Avatar?.Id == batch.AvatarId
                && IsPendingConnectionInstanceCurrent(conn, batch.InstanceKey);
        }

        private void ApplyPendingSelfCastBehaviorCancel(PendingClientActionInputBatch batch, ushort componentId, byte generation)
        {
            if (_pendingSelfCastBehaviorActions.TryGetValue(batch.ConnId, out PendingSelfCastAction pending)
                && pending.ComponentId == componentId
                && pending.ActionResponseId == generation
                && pending.PlayerEntityId == batch.AvatarId
                && ReferenceEquals(pending.Conn, batch.Connection)
                && _connections.TryGetValue(batch.ConnId, out RRConnection conn)
                && ReferenceEquals(conn, batch.Connection)
                && conn.UnitBehaviorId == componentId
                && IsPendingConnectionInstanceCurrent(conn, batch.InstanceKey)
                && IsSelfCastActionCurrent(pending))
            {
                DiscardPendingSelfCastBehaviorAction(conn);
            }
        }

        private bool IsPendingClientActionMessageSelected(int connId, uint packetWriterTick, int messageIndex)
        {
            return _clientActionInputs.IsSelected(connId, packetWriterTick, messageIndex);
        }

        private void ApplyPendingClientActionInputBatches(uint simulationTick)
        {
            _clientActionInputs.Drain(simulationTick, _applyClientActionBatch ??= ApplyPendingClientActionInputBatch);

            // A new local action replaces the waiting action before Behavior::update
            // can promote it, even on the first tick with a free action slot.
            PromotePendingPlayerUsePositionBehaviorActions(simulationTick);
        }

        private void ApplyPendingClientActionInputBatch(PendingClientActionInputBatch batch, uint simulationTick)
        {
            RRConnection conn = batch.Connection;
            int nextActionIndex = 0;
            int actionCount = batch.Actions?.Count ?? 0;
            for (int messageIndex = 0; messageIndex < batch.Messages.Count; messageIndex++)
            {
                _clientActionInputs.SelectMessage(messageIndex);
                ClientActionInput action = nextActionIndex < actionCount && batch.Actions[nextActionIndex].MessageIndex == messageIndex
                    ? batch.Actions[nextActionIndex++]
                    : default;
                if (action.Kind == ClientActionInputKind.Summon && _clientActionInputs.TryConsumeSummon(action.Summon))
                    CombatRuntime.Instance.AdmitSummonInitialization(action.Summon.EntityId, simulationTick);

                ApplyPendingHeroStatInput(batch.ConnId, batch.PacketWriterTick, messageIndex);
                byte[] message = batch.Messages[messageIndex];
                _unitContainer?.ApplyPendingConsumableModifierAdmission(conn, message, simulationTick, messageIndex);
                ApplyPendingHotbarPassiveAdmission(conn, message, simulationTick, messageIndex);
                _equipment?.ApplyPendingAdmission(conn, message);
                ApplyPendingPlayerUseTargetActionInputs(simulationTick);
                ApplyPendingPlayerUsePositionActionInputs(simulationTick);
                ApplyPendingSelfCastActionInputs(simulationTick);
                ApplyPendingOwnerClientControlInputs(simulationTick);
                ApplyPendingPlayerCancelActionInputs(simulationTick);

                // Apply the owner action at its wire position. A later stun can interrupt the preceding attack.
                switch (action.Kind)
                {
                    case ClientActionInputKind.Stun:
                        if (action.ComponentId == conn.UnitBehaviorId && IsPendingOwnerInputCurrent(batch))
                            StartPlayerStun(conn, simulationTick);
                        break;
                    case ClientActionInputKind.GroupWarp:
                        AdmitOwnerGroupGotoWarp(batch, action.Warp, simulationTick);
                        break;
                    case ClientActionInputKind.BehaviorCancel:
                        ApplyPendingSelfCastBehaviorCancel(batch, action.ComponentId, action.Generation);
                        break;
                    case ClientActionInputKind.Movement:
                        if (action.ComponentId == conn.UnitBehaviorId && IsPendingOwnerInputCurrent(batch))
                            AdmitOwnerAckFollowClientRecords(conn, message, simulationTick, batch.ClientEntityUpdateSerial);
                        break;
                    case ClientActionInputKind.Activation:
                        if (IsPendingOwnerInputCurrent(batch))
                            ApplyOwnerActivation(batch, action, message);
                        break;
                }
            }
        }

        private void ApplyOwnerActivation(PendingClientActionInputBatch batch, ClientActionInput action, byte[] message)
        {
            RRConnection conn = batch.Connection;
            if (_companionActivations.Remove(message, out var owner))
            {
                if (ReferenceEquals(owner, conn))
                    QueuePendingGnomeAction(conn, (ushort)conn.UnitBehaviorId, message[4], message[6], 0, action.TargetId, activate: true);
            }
            else if (!action.Approach)
                CompleteImmediateActivation(conn, message);
            else if (conn.UseTargetMovingActive && conn.UseTargetMovingActivate
                && conn.UseTargetMovingActivateTargetId == action.TargetId)
                AdmitPlayerActivateAction(conn, batch.PacketWriterTick, action.MessageIndex, conn.UnitFollowClientReceivedOrdinal);
        }
    }
}
