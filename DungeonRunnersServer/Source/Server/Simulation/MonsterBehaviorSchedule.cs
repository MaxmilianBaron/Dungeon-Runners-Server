using System;
using System.Collections.Generic;
using DungeonRunners.Combat;
using DungeonRunners.Combat.Behavior;

namespace DungeonRunners.Networking
{
    internal enum PendingMonsterBehaviorKind
    {
        AttackStop,
        Attack,
        Follow
    }

    internal struct PendingMonsterBehaviorUpdate
    {
        public PendingMonsterBehaviorKind Kind;
        public uint EntityId;
        public uint BehaviorId;
        public string InstanceKey;
        public int ConnId;
        public uint TargetEntityId;
        public byte UseFlags;
        public byte SessionId;
        public bool UseTargetAction;
        public uint AdmissionTick;
        public bool PacketQueued;
        public bool SimulationApplied;
        public uint SimulationApplyTick;
        public uint WireSimulationApplyTick;
        public uint WireOrder;
        public int WireConnId;
        public uint WireMessageOrder;
        public byte BehaviorGenerationAtWire;
        public MonsterBehavior2.ActionSlot BehaviorCurrentAtWire;
        public MonsterBehavior2.ActionSlot BehaviorAlternateAtWire;
        public MonsterBehavior2.ActionSlot BehaviorPendingAtWire;
        public bool BehaviorInterruptLockedAtWire;
        public DirectWeaponHit DirectPlayerHit;
        public readonly uint DirectPlayerWeaponHitTick => DirectPlayerHit.Tick;
        public uint PlayerDamageTick;
        public bool ProximityAttackInput;
        public uint QueuedTick;
    }

    internal readonly record struct MonsterBehaviorMessage(ushort ComponentId, PendingMonsterBehaviorKind Kind)
    {
        public static bool TryRead(byte[] message, out MonsterBehaviorMessage result)
        {
            result = default;
            if (message == null || message.Length < 4 || message[0] != 0x35)
                return false;

            var kind = message[3] switch
            {
                0x05 => PendingMonsterBehaviorKind.AttackStop,
                0x04 when message.Length >= 5 => message[4] switch
                {
                    0x16 => PendingMonsterBehaviorKind.Follow,
                    0x50 or 0xF0 => PendingMonsterBehaviorKind.Attack,
                    _ => (PendingMonsterBehaviorKind?)null
                },
                _ => null
            };

            if (kind is not { } parsed)
                return false;

            result = new MonsterBehaviorMessage((ushort)(message[1] | message[2] << 8), parsed);
            return true;
        }
    }

    internal enum MonsterBehaviorAdmission
    {
        Local,
        Wire,
        WireAfterLocal
    }

    // Owned by the simulation thread. Network serialization and combat commits stay with the caller.
    internal sealed class MonsterBehaviorSchedule
    {
        internal delegate void ObserveFlushedUpdate(ref PendingMonsterBehaviorUpdate update, uint order);

        private List<PendingMonsterBehaviorUpdate> _updates = new();

        public bool HasPending => _updates.Count != 0;

        public bool Enqueue(PendingMonsterBehaviorUpdate update)
        {
            for (int i = 0; i < _updates.Count; i++)
            {
                var pending = _updates[i];
                if (pending.EntityId != update.EntityId
                    || (pending.Kind == PendingMonsterBehaviorKind.Follow) != (update.Kind == PendingMonsterBehaviorKind.Follow)
                    || !string.Equals(pending.InstanceKey, update.InstanceKey, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!pending.PacketQueued && !pending.SimulationApplied)
                {
                    _updates[i] = update;
                    return true;
                }

                if (pending.Kind == update.Kind && pending.TargetEntityId == update.TargetEntityId && pending.SessionId == update.SessionId)
                    return false;
            }

            // A locally scheduled attack can precede work that has a later admission tick.
            if (update.Kind == PendingMonsterBehaviorKind.Attack && update.SimulationApplyTick != 0)
            {
                int index = _updates.FindIndex(pending => pending.AdmissionTick > update.AdmissionTick);
                if (index >= 0)
                {
                    _updates.Insert(index, update);
                    return true;
                }
            }

            _updates.Add(update);
            return true;
        }

        public void CancelEntity(uint entityId)
        {
            _updates.RemoveAll(update => update.EntityId == entityId);
        }

        public void CancelConnection(int connId, uint avatarEntityId)
        {
            _updates.RemoveAll(update => update.ConnId == connId
                || (avatarEntityId != 0 && update.TargetEntityId == avatarEntityId));
        }

        public bool CancelUnpublishedFollow(uint entityId, uint targetEntityId)
        {
            return _updates.RemoveAll(update => update.Kind == PendingMonsterBehaviorKind.Follow
                && update.EntityId == entityId && update.TargetEntityId == targetEntityId
                && !update.PacketQueued && !update.SimulationApplied) != 0;
        }

        public IReadOnlyList<PendingMonsterBehaviorUpdate> TakeWriterBatch()
        {
            if (_updates.Count == 0)
                return Array.Empty<PendingMonsterBehaviorUpdate>();

            // Work deferred by the writer is queued for the next pass.
            var batch = _updates;
            _updates = new List<PendingMonsterBehaviorUpdate>(batch.Count);
            return batch;
        }

        public bool TryRecordWireMessage(
            MonsterBehaviorMessage message, int connId, uint messageOrder,
            Func<PendingMonsterBehaviorUpdate, int?> resolveOwnerConnId, out PendingMonsterBehaviorUpdate matched)
        {
            for (int i = 0; i < _updates.Count; i++)
            {
                var update = _updates[i];
                if (!update.PacketQueued || update.WireSimulationApplyTick != 0 || update.WireMessageOrder != 0
                    || update.Kind != message.Kind || (ushort)update.BehaviorId != message.ComponentId
                    || resolveOwnerConnId(update) != connId)
                    continue;

                update.WireConnId = connId;
                update.WireMessageOrder = messageOrder;
                _updates[i] = update;
                matched = update;
                return true;
            }

            matched = default;
            return false;
        }

        public void RecordWriterFlush(uint writerTick, ObserveFlushedUpdate observe)
        {
            Dictionary<uint, uint> behaviorBarriers = null;
            uint order = 0;
            for (int i = 0; i < _updates.Count; i++)
            {
                var update = _updates[i];
                if (!update.PacketQueued || update.WireSimulationApplyTick != 0)
                    continue;

                uint applyTick = writerTick;
                if (behaviorBarriers != null && behaviorBarriers.TryGetValue(update.EntityId, out uint barrier))
                    applyTick = Math.Max(applyTick, barrier);

                if (update.SimulationApplied && update.SimulationApplyTick != 0)
                    applyTick = update.SimulationApplyTick;
                else if (update.Kind == PendingMonsterBehaviorKind.AttackStop)
                    applyTick = Math.Max(applyTick, update.SimulationApplyTick);

                if (!update.SimulationApplied && applyTick > writerTick)
                    (behaviorBarriers ??= new Dictionary<uint, uint>())[update.EntityId] = applyTick;

                update.SimulationApplyTick = applyTick;
                update.WireSimulationApplyTick = writerTick;
                order++;
                update.WireOrder = update.WireMessageOrder != 0 ? update.WireMessageOrder : order;
                observe(ref update, order);
                _updates[i] = update;
            }
        }

        public void Apply(
            uint tick, Func<PendingMonsterBehaviorUpdate, bool> isCurrent,
            Func<PendingMonsterBehaviorUpdate, uint, MonsterBehaviorAdmission, bool> commit,
            Action<uint, uint> releaseTargetScan)
        {
            List<uint> releaseOrder = null;
            HashSet<uint> releaseSeen = null;
            for (int i = 0; i < _updates.Count;)
            {
                var update = _updates[i];
                if (!isCurrent(update))
                {
                    _updates.RemoveAt(i);
                    continue;
                }

                bool hasWireTick = update.PacketQueued && update.WireSimulationApplyTick != 0;
                bool wireReached = hasWireTick && tick >= update.WireSimulationApplyTick;
                if (update.SimulationApplied)
                {
                    if (!hasWireTick)
                    {
                        i++;
                        continue;
                    }

                    if (update.Kind == PendingMonsterBehaviorKind.Attack && wireReached
                        && commit(update, tick, MonsterBehaviorAdmission.WireAfterLocal))
                        QueueTargetScanRelease(update.EntityId);
                    _updates.RemoveAt(i);
                    continue;
                }

                if (update.SimulationApplyTick == 0 || tick < update.SimulationApplyTick
                    || (update.Kind != PendingMonsterBehaviorKind.Attack && !update.PacketQueued))
                {
                    i++;
                    continue;
                }

                var admission = wireReached ? MonsterBehaviorAdmission.Wire : MonsterBehaviorAdmission.Local;
                bool committed = commit(update, tick, admission);
                if (committed)
                    QueueTargetScanRelease(update.EntityId);

                if (!committed || update.PacketQueued)
                {
                    _updates.RemoveAt(i);
                    continue;
                }

                update.SimulationApplied = true;
                _updates[i++] = update;
            }

            if (releaseOrder != null)
                foreach (uint entityId in releaseOrder)
                    releaseTargetScan(entityId, tick);

            void QueueTargetScanRelease(uint entityId)
            {
                if ((releaseSeen ??= new HashSet<uint>()).Add(entityId))
                    (releaseOrder ??= new List<uint>()).Add(entityId);
            }
        }
    }
}
