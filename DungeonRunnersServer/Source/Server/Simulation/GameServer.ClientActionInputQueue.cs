using System;
using System.Collections.Generic;

namespace DungeonRunners.Networking
{
    public partial class GameServer
    {
        private enum ClientActionInputKind : byte
        {
            None,
            Summon,
            Stun,
            BehaviorCancel,
            Movement,
            GroupWarp,
            Activation
        }

        private readonly record struct ClientActionInput(
            int MessageIndex,
            ClientActionInputKind Kind,
            ushort ComponentId = 0,
            byte Generation = 0,
            ushort TargetId = 0,
            bool Approach = false,
            PendingGroupGotoWarpInput Warp = null,
            PendingSummonInput Summon = null);

        private sealed class PendingSummonInput(uint entityId)
        {
            public uint EntityId { get; } = entityId;
        }

        private readonly record struct PendingClientActionInputBatch(
            RRConnection Connection,
            IReadOnlyList<byte[]> Messages,
            uint PacketWriterTick,
            uint ClientEntityUpdateSerial,
            uint AvatarId,
            string InstanceKey,
            IReadOnlyList<ClientActionInput> Actions)
        {
            public int ConnId => Connection.ConnId;
        }

        // All operations run on the server's simulation thread.
        private sealed class ClientActionInputQueue
        {
            private readonly Queue<PendingClientActionInputBatch> _batches = new();
            private readonly Dictionary<uint, PendingSummonInput> _summons = new();
            private PendingClientActionInputBatch? _currentBatch;
            private int _messageIndex;

            public bool IsAdmitting => _currentBatch.HasValue;

            public void Enqueue(PendingClientActionInputBatch batch)
            {
                _batches.Enqueue(batch);
            }

            public PendingSummonInput ScheduleSummon(uint entityId)
            {
                if (_summons.ContainsKey(entityId))
                    return null;

                var input = new PendingSummonInput(entityId);
                _summons.Add(entityId, input);
                return input;
            }

            public void CancelSummon(uint entityId)
            {
                _summons.Remove(entityId);
            }

            public bool TryConsumeSummon(PendingSummonInput input)
            {
                // A cancelled summon may have been replaced by another using the same entity ID.
                return _summons.TryGetValue(input.EntityId, out var current)
                    && ReferenceEquals(current, input)
                    && _summons.Remove(input.EntityId);
            }

            public void SelectMessage(int messageIndex)
            {
                _messageIndex = messageIndex;
            }

            public bool IsSelected(int connId, uint packetWriterTick, int messageIndex)
            {
                return _currentBatch is not { } batch
                    || (batch.ConnId == connId && batch.PacketWriterTick == packetWriterTick && _messageIndex == messageIndex);
            }

            public void Drain(uint simulationTick, Action<PendingClientActionInputBatch, uint> apply)
            {
                if (IsAdmitting)
                    throw new InvalidOperationException("Client action input admission cannot be reentered");

                while (_batches.TryPeek(out var batch) && batch.PacketWriterTick <= simulationTick)
                {
                    _batches.Dequeue();
                    _currentBatch = batch;
                    try
                    {
                        apply(batch, simulationTick);
                    }
                    finally
                    {
                        _currentBatch = null;
                        _messageIndex = 0;
                    }
                }
            }
        }
    }
}
