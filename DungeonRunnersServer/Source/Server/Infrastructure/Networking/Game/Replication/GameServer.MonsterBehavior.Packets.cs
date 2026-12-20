using System;
using System.Collections.Generic;
using DungeonRunners.Combat;
using DungeonRunners.Core;
using DungeonRunners.Engine;
using DungeonRunners.Networking.EntitySynchInfo;

namespace DungeonRunners.Networking
{
    public partial class GameServer
    {
        private void FlushPendingMonsterBehaviorUpdates(uint writerTick)
        {
            foreach (var update in _monsterBehaviorSchedule.TakeWriterBatch())
            {
                if (!IsPendingMonsterBehaviorInputCurrent(update))
                    continue;
                switch (update.Kind)
                {
                    case PendingMonsterBehaviorKind.AttackStop:
                        FlushPendingMonsterAttackStopUpdate(update, writerTick);
                        break;
                    case PendingMonsterBehaviorKind.Attack:
                        FlushPendingMonsterAttackUpdate(update, writerTick);
                        break;
                    case PendingMonsterBehaviorKind.Follow:
                        FlushPendingMonsterFollowUpdate(update, writerTick);
                        break;
                }
            }
        }

        private void FlushPendingMonsterFollowUpdate(PendingMonsterBehaviorUpdate update, uint writerTick)
        {
            Monster monster = CombatRuntime.Instance.GetMonster(update.EntityId);
            if (monster == null || !monster.IsAlive || CombatRuntime.Instance.PeekMonsterCurrentHPWire(monster) == 0)
                return;
            if (!update.PacketQueued && writerTick < update.AdmissionTick)
            {
                uint directHitLocalApplyTick = update.DirectPlayerWeaponHitTick != 0
                    ? unchecked(update.DirectPlayerWeaponHitTick + (uint)(CLIENT_ENTITY_MESSAGE_RATIO + 1))
                    : 0;
                if (update.DirectPlayerWeaponHitTick != 0
                    && writerTick >= update.DirectPlayerWeaponHitTick
                    && writerTick <= directHitLocalApplyTick
                    && update.SimulationApplyTick == 0
                    && monster.FollowInputPending
                    && monster.FollowInputTargetId == update.TargetEntityId
                    && monster.FollowInputApplyTick == uint.MaxValue
                    && WeaponUseRuntime.Instance.WasDirectPlayerWeaponHitAppliedAtTick(update.TargetEntityId, update.DirectPlayerWeaponHitTick))
                {
                    uint localApplyTick = directHitLocalApplyTick;
                    update.SimulationApplyTick = localApplyTick;
                    monster.FollowInputApplyTick = localApplyTick;
                    Debug.LogError($"[MON-FOLLOW-SIM] scheduled {monster.Name}#{monster.EntityId} target={update.TargetEntityId} directHitTick={update.DirectPlayerWeaponHitTick} writerTick={writerTick} localApplyTick={localApplyTick} packetAdmissionTick={update.AdmissionTick} sourceFunction=ServerEntityManager::update@0x005DEB90->ClientEntityManager::update@0x005D9E30");
                }
                QueuePendingMonsterBehaviorUpdate(update, "MON-FOLLOW-DEFER");
                Debug.LogError($"[MON-FOLLOW-PACKET] deferred {monster.Name}#{monster.EntityId} target={update.TargetEntityId} writerTick={writerTick} admissionTick={update.AdmissionTick} sourceFunction=Follow::writeData");
                return;
            }
            if (!update.PacketQueued
                && update.DirectPlayerWeaponHitTick != 0
                && writerTick == update.AdmissionTick)
            {
                if (WeaponUseRuntime.Instance.WasDirectPlayerWeaponHitAppliedAtTick(update.TargetEntityId, update.DirectPlayerWeaponHitTick))
                {
                    QueuePendingMonsterBehaviorUpdate(update, "MON-FOLLOW-DEFER-DIRECT-HIT-PHASE");
                    Debug.LogError($"[MON-FOLLOW-PACKET] deferred {monster.Name}#{monster.EntityId} target={update.TargetEntityId} writerTick={writerTick} directHitTick={update.DirectPlayerWeaponHitTick} admissionTick={update.AdmissionTick} sourceFunction=ServerEntityManager::update@0x005DEB90->ClientEntityManager::update@0x005D9E30");
                    return;
                }
            }
            RRConnection targetOwnerConn = FindConnectionByAvatarEntityId(update.TargetEntityId);
            if (!update.PacketQueued)
            {
                bool sent = false;
                foreach (var recipient in GetMonsterInstanceRecipients(update.EntityId))
                {
                    if (recipient == null || !recipient.IsConnected) continue;
                    if (!EnsureMonsterSpawnQueuedForRecipient(recipient, monster, "MON-FOLLOW")) continue;
                    ushort remoteAvatarTargetId = ResolveRemoteAvatarEntityId(recipient, targetOwnerConn, update.TargetEntityId);
                    if (remoteAvatarTargetId == 0) continue;
                    EntitySynchInfoDecision decision = ResolveMonsterReplicationHP(recipient, monster, (ushort)update.BehaviorId, 0x04, EntitySynchInfoContext.MonsterAction, "MON-FOLLOW", writerTick);
                    if (decision.HPWire == 0) continue;
                    if ((decision.Flags & 0x02) != 0 && !TryPrimeMonsterHPBeforeSynch(recipient, monster, decision.HPWire, "MON-FOLLOW"))
                        continue;
                    var packet = CombatPackets.BuildMonsterFollowPacket(update.BehaviorId, remoteAvatarTargetId, decision.ToResolved(monster.EntityId, update.BehaviorId, 0x04, "MON-FOLLOW client-writer"));
                    recipient.MessageQueue.Enqueue(packet);
                    sent = true;
                    if (VerboseMonsterDiag) Debug.LogError($"[MON-FOLLOW-FLUSH] {monster.Name}#{monster.EntityId} behavior={update.BehaviorId} target={update.TargetEntityId} remoteTarget={remoteAvatarTargetId} hp={decision.HPWire} conn={recipient.ConnId} sourceFunction=Follow::readData@0x5227A0");
                }
                if (!sent)
                {
                    QueuePendingMonsterBehaviorUpdate(update, "MON-FOLLOW-WAIT-RECIPIENT");
                    return;
                }
                update.PacketQueued = true;
                monster.FollowClientVisible = true;
                Debug.LogError($"[MON-FOLLOW-PACKET] queued {monster.Name}#{monster.EntityId} target={update.TargetEntityId} writerTick={writerTick} simulationApplyTick=awaiting-wire-flush sourceFunction=Follow::writeData");
            }
            QueuePendingMonsterBehaviorUpdate(update, "MON-FOLLOW-SIM");
        }

        private void FlushPendingMonsterAttackStopUpdate(PendingMonsterBehaviorUpdate update, uint writerTick)
        {
            if (!_connections.TryGetValue(update.ConnId, out var targetConn) || targetConn == null || !targetConn.IsConnected)
                return;

            Monster monster = CombatRuntime.Instance.GetMonster(update.EntityId);
            CombatRuntime.Instance.TryGetCombatTarget(update.TargetEntityId, out CombatTarget target);
            if (monster == null || target == null)
                return;
            if (!monster.FollowClientVisible && !update.SimulationApplied)
            {
                update.Kind = PendingMonsterBehaviorKind.Attack;
                QueuePendingMonsterBehaviorUpdate(update, "MON-ATTACK");
                return;
            }
            if (!monster.IsAlive || CombatRuntime.Instance.PeekMonsterCurrentHPWire(monster) == 0)
            {
                monster.AttackClientVisible = false;
                return;
            }

            uint validationTick = unchecked(writerTick + 1);
            if (!update.PacketQueued
                && TryGetPendingPlayerSkillDamageTick(update.TargetEntityId, update.EntityId, out uint pendingSkillDamageTick)
                && pendingSkillDamageTick == writerTick)
            {
                QueuePendingMonsterBehaviorUpdate(update, "MON-ATTACK-STOP-DEFER-SKILL-DAMAGE");
                Debug.LogError($"[MON-ATTACK-STOP-PACKET] deferred {monster.Name}#{monster.EntityId} target={update.TargetEntityId} writerTick={writerTick} pendingSkillDamageTick={pendingSkillDamageTick} sourceFunction=ServerEntityManager::updateClients@0x005DF010-before-ServerEntityManager::updateEntities@0x005E12F0");
                return;
            }
            if (!update.PacketQueued
                && WeaponUseRuntime.Instance.TryGetPendingPlayerWeaponHitTick(update.TargetEntityId, update.EntityId, out uint pendingHitTick)
                && pendingHitTick >= validationTick)
            {
                QueuePendingMonsterBehaviorUpdate(update, "MON-ATTACK-STOP-DEFER-HIT");
                Debug.LogError($"[MON-ATTACK-STOP-PACKET] deferred {monster.Name}#{monster.EntityId} target={update.TargetEntityId} writerTick={writerTick} pendingHitTick={pendingHitTick} validationTick={validationTick} sourceFunction=Weapon::update-before-Behavior::processUpdate");
                return;
            }

            bool ownerUsesPreLocalDamageHP = false;
            if (!update.PacketQueued)
            {
                bool sent = false;
                foreach (var recipient in GetMonsterInstanceRecipients(update.EntityId))
                {
                    if (recipient == null || !recipient.IsConnected) continue;
                    bool recipientMonsterSpawnWasSent = _monsterSpawnSentByConn.TryGetValue(recipient.ConnId, out HashSet<uint> recipientSpawnedMonsters)
                        && recipientSpawnedMonsters.Contains(monster.EntityId);
                    if (!EnsureMonsterSpawnQueuedForRecipient(recipient, monster, "MON-ATTACK-STOP")) continue;
                    var hit = PendingOwnerHit.ForWriter(update, writerTick, CLIENT_ENTITY_MESSAGE_RATIO + 1,
                        recipient.ConnId == targetConn.ConnId && recipientMonsterSpawnWasSent);
                    EntitySynchInfoDecision decision = ResolveMonsterReplicationHP(recipient, monster,
                        (ushort)update.BehaviorId, 0x05, EntitySynchInfoContext.MonsterAction, "MON-ATTACK-STOP", writerTick, hit);
                    ownerUsesPreLocalDamageHP |= decision.HPWire != monster.CurrentHPWire;
                    if (decision.HPWire == 0) continue;
                    if ((decision.Flags & 0x02) != 0 && !TryPrimeMonsterHPBeforeSynch(recipient, monster, decision.HPWire, "MON-ATTACK-STOP"))
                        continue;
                    recipient.MessageQueue.Enqueue(CombatPackets.BuildMonsterActionStopPacket(
                        update.BehaviorId,
                        decision.ToResolved(monster.EntityId, update.BehaviorId, 0x05, "MON-ATTACK-STOP client-writer")));
                    sent = true;
                }
                if (!sent)
                {
                    QueuePendingMonsterBehaviorUpdate(update, "MON-ATTACK-STOP-WAIT-RECIPIENT");
                    return;
                }
                update.PacketQueued = true;
                Debug.LogError($"[MON-ATTACK-STOP-PACKET] queued {monster.Name}->{target.Name} behavior={update.BehaviorId} session={update.SessionId} writerTick={writerTick} hpSource={(ownerUsesPreLocalDamageHP ? "client-prelocal-damage" : "simulation-current-hp")} simulationApplyTick=awaiting-wire-flush");
            }
            QueuePendingMonsterBehaviorUpdate(update, "MON-ATTACK-STOP-SIM");
        }

        private void FlushPendingMonsterAttackUpdate(PendingMonsterBehaviorUpdate update, uint writerTick)
        {
            if (!_connections.TryGetValue(update.ConnId, out var targetConn) || targetConn == null || !targetConn.IsConnected)
                return;

            Monster monster = CombatRuntime.Instance.GetMonster(update.EntityId);
            CombatRuntime.Instance.TryGetCombatTarget(update.TargetEntityId, out CombatTarget target);
            if (monster == null || target == null)
                return;
            if (monster.FollowClientVisible)
            {
                update.Kind = PendingMonsterBehaviorKind.AttackStop;
                FlushPendingMonsterAttackStopUpdate(update, writerTick);
                return;
            }
            if (writerTick < update.AdmissionTick)
            {
                QueuePendingMonsterBehaviorUpdate(update, "MON-ATTACK");
                Debug.LogError($"[MON-ATTACK-FLUSH-DEFER] {monster.Name}->{target.Name} behavior={update.BehaviorId} session={update.SessionId} admissionTick={update.AdmissionTick} writerTick={writerTick}");
                return;
            }
            if (update.SimulationApplyTick != 0 && !update.SimulationApplied)
            {
                QueuePendingMonsterBehaviorUpdate(update, "MON-ATTACK-DEFER-LOCAL-HIT");
                Debug.LogError($"[MON-ATTACK-PACKET] deferred {monster.Name}#{monster.EntityId} target={update.TargetEntityId} writerTick={writerTick} localApplyTick={update.SimulationApplyTick} sourceFunction=Weapon::update-before-Behavior::processUpdate");
                return;
            }
            if (update.SimulationApplyTick != 0
                && update.SimulationApplied
                && writerTick == update.SimulationApplyTick)
            {
                QueuePendingMonsterBehaviorUpdate(update, "MON-ATTACK-DEFER-DIRECT-HIT-PHASE");
                Debug.LogError($"[MON-ATTACK-PACKET] deferred {monster.Name}#{monster.EntityId} target={update.TargetEntityId} writerTick={writerTick} localApplyTick={update.SimulationApplyTick} sourceFunction=ServerEntityManager::update@0x005DEB90->ClientEntityManager::update@0x005D9E30");
                return;
            }
            if (!update.PacketQueued
                && TryGetPendingPlayerSkillDamageTick(update.TargetEntityId, update.EntityId, out uint pendingSkillDamageTick)
                && pendingSkillDamageTick == writerTick)
            {
                QueuePendingMonsterBehaviorUpdate(update, "MON-ATTACK-DEFER-SKILL-DAMAGE");
                Debug.LogError($"[MON-ATTACK-PACKET] deferred {monster.Name}#{monster.EntityId} target={update.TargetEntityId} writerTick={writerTick} pendingSkillDamageTick={pendingSkillDamageTick} sourceFunction=ServerEntityManager::updateClients@0x005DF010-before-ServerEntityManager::updateEntities@0x005E12F0");
                return;
            }
            if (!update.PacketQueued
                && WeaponUseRuntime.Instance.TryGetPendingPlayerWeaponHitTick(update.TargetEntityId, update.EntityId, out uint pendingHitTick)
                && pendingHitTick == writerTick)
            {
                QueuePendingMonsterBehaviorUpdate(update, "MON-ATTACK-DEFER-HIT");
                if (ServerDiagnostics.IsEnabled("desyncForensicsTracking"))
                    Debug.LogError($"[MON-ATTACK-PACKET] deferred {monster.Name}#{monster.EntityId} target={update.TargetEntityId} writerTick={writerTick} pendingHitTick={pendingHitTick} sourceFunction=Weapon::update@0x00591980-before-Behavior::processUpdate@0x00515620");
                CombatRuntime.Instance.TraceDesyncForensics(monster, "packet-defer", "MON-ATTACK-DEFER-HIT", target, null, null, null, writerTick, null);
                return;
            }
            bool targetMonsterSpawnWasSent = _monsterSpawnSentByConn.TryGetValue(targetConn.ConnId, out HashSet<uint> targetSpawnedMonsters)
                && targetSpawnedMonsters.Contains(monster.EntityId);
            if (!EnsureMonsterSpawnQueuedForRecipient(targetConn, monster, "MON-ATTACK"))
                return;
            if (!monster.IsAlive || CombatRuntime.Instance.PeekMonsterCurrentHPWire(monster) == 0)
            {
                monster.AttackClientVisible = false;
                Debug.LogError($"[MON-ATTACK-FLUSH-SKIP] dead {monster.Name}#{monster.EntityId} behavior={update.BehaviorId} session={update.SessionId} queuedTick={update.QueuedTick} writerTick={writerTick}");
                return;
            }

            var hit = PendingOwnerHit.ForWriter(update, writerTick, CLIENT_ENTITY_MESSAGE_RATIO + 1, targetMonsterSpawnWasSent);
            EntitySynchInfoDecision decision = ResolveMonsterReplicationHP(targetConn, monster, (ushort)update.BehaviorId,
                0x04, EntitySynchInfoContext.MonsterAction, "MON-ATTACK", writerTick, hit);
            bool ownerUsesPreLocalDamageHP = decision.HPWire != monster.CurrentHPWire;
            if (!monster.IsAlive || decision.HPWire == 0 || CombatRuntime.Instance.PeekMonsterCurrentHPWire(monster) == 0)
            {
                monster.AttackClientVisible = false;
                Debug.LogError($"[MON-ATTACK-FLUSH-SKIP] client-writer-dead {monster.Name}#{monster.EntityId} behavior={update.BehaviorId} session={update.SessionId} hp={decision.HPWire} queuedTick={update.QueuedTick} writerTick={writerTick}");
                return;
            }
            if ((decision.Flags & 0x02) != 0 && !TryPrimeMonsterHPBeforeSynch(targetConn, monster, decision.HPWire, "MON-ATTACK"))
            {
                string hpState = CombatRuntime.Instance.DescribeMonsterHPState(monster);
                Debug.LogError($"[MON-ATTACK] primer unresolved; continuing with client-writer HP {monster.Name}->{target.Name} behavior={update.BehaviorId} session={update.SessionId} hp={decision.HPWire} hpState={hpState}");
            }
            bool ownerActionAlreadyAdmitted = IsOwnerMonsterAttackAlreadyAdmitted(update, targetConn, monster);
            if (!ownerActionAlreadyAdmitted)
            {
                byte[] packet = CombatPackets.BuildMonsterAttackPacket(
                    monster.EntityId,
                    update.BehaviorId,
                    (ushort)update.TargetEntityId,
                    update.UseFlags,
                    decision.ToResolved(monster.EntityId, update.BehaviorId, 0x04, "MON-ATTACK client-writer"),
                    update.UseTargetAction,
                    false);
                targetConn.MessageQueue.Enqueue(packet);
            }
            foreach (var recipient in GetMonsterInstanceRecipients(update.EntityId))
            {
                if (recipient == null || recipient.ConnId == targetConn.ConnId || !recipient.IsConnected) continue;
                if (!EnsureMonsterSpawnQueuedForRecipient(recipient, monster, "MON-ATTACK")) continue;
                ushort remoteAvatarTargetId = ResolveRemoteAvatarEntityId(recipient, targetConn, update.TargetEntityId);
                if (remoteAvatarTargetId == 0) continue;
                EntitySynchInfoDecision recipientDecision = ownerUsesPreLocalDamageHP
                    ? ResolveMonsterReplicationHP(recipient, monster, (ushort)update.BehaviorId, 0x04, EntitySynchInfoContext.MonsterAction, "MON-ATTACK", writerTick)
                    : decision;
                if (recipientDecision.HPWire == 0)
                    continue;
                if ((recipientDecision.Flags & 0x02) != 0)
                    TryPrimeMonsterHPBeforeSynch(recipient, monster, recipientDecision.HPWire, "MON-ATTACK");
                byte[] recipientPacket = CombatPackets.BuildMonsterAttackPacket(
                    monster.EntityId,
                    update.BehaviorId,
                    remoteAvatarTargetId,
                    update.UseFlags,
                    recipientDecision.ToResolved(monster.EntityId, update.BehaviorId, 0x04, "MON-ATTACK client-writer"),
                    update.UseTargetAction,
                    false);
                recipient.MessageQueue.Enqueue(recipientPacket);
            }
            if (ownerActionAlreadyAdmitted)
            {
                monster.AttackClientVisible = true;
                LogPlayerHPVisibleEvent(targetConn, $"MonsterAttackStarted {monster.Name}#{monster.EntityId}");
                Debug.LogError($"[MON-ATTACK-FLUSH] client AttackTarget2 {monster.Name}->{target.Name} behavior={update.BehaviorId} session={update.SessionId} flags={update.UseFlags} target={update.TargetEntityId} hp={decision.HPWire} hpSource={(ownerUsesPreLocalDamageHP ? "client-prelocal-damage" : "simulation-current-hp")} ownerAction=already-admitted queuedTick={update.QueuedTick} writerTick={writerTick} localApplyTick={update.SimulationApplyTick} queue={targetConn.MessageQueue.Count}");
                return;
            }
            if (!update.SimulationApplied && update.SimulationApplyTick == 0)
                update.SimulationApplyTick = writerTick;
            update.PacketQueued = true;
            QueuePendingMonsterBehaviorUpdate(update, "MON-ATTACK-SIM");
            monster.AttackClientVisible = true;
            LogPlayerHPVisibleEvent(targetConn, $"MonsterAttackStarted {monster.Name}#{monster.EntityId}");
            Debug.LogError($"[MON-ATTACK-FLUSH] client {(update.UseTargetAction ? "UseTarget" : "AttackTarget2")} {monster.Name}->{target.Name} behavior={update.BehaviorId} session={update.SessionId} flags={update.UseFlags} target={update.TargetEntityId} hp={decision.HPWire} hpSource={(ownerUsesPreLocalDamageHP ? "client-prelocal-damage" : "simulation-current-hp")} ownerAction=wire queuedTick={update.QueuedTick} writerTick={writerTick} localApplyTick={update.SimulationApplyTick} queue={targetConn.MessageQueue.Count}");
        }

        private static bool IsOwnerMonsterAttackAlreadyAdmitted(PendingMonsterBehaviorUpdate update, RRConnection targetConn, Monster monster)
        {
            return update.SimulationApplied
                && !update.UseTargetAction
                && !update.ProximityAttackInput
                && update.DirectPlayerWeaponHitTick == 0
                && targetConn != null
                && targetConn.Avatar != null
                && targetConn.Avatar.Id == update.TargetEntityId
                && monster?.Behavior?.AttackTarget2Active == true;
        }

        private bool TryPrimeMonsterHPBeforeSynch(RRConnection conn, Monster monster, uint hpWire, string source)
        {
            if (conn == null || monster == null) return false;
            if (!VerboseMonsterDiag) return true;
            string hpState = CombatRuntime.Instance.DescribeMonsterHPState(monster);
            Debug.LogError($"[MON-HP-PRIMER] suffix current {monster.Name}#{monster.EntityId} hpWire={hpWire}/{monster.MaxHPWire} source={source} {hpState}");
            return true;
        }

    }
}
