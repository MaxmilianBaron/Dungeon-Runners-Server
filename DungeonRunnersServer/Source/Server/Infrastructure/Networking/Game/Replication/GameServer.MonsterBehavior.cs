using System;
using System.Collections.Generic;
using DungeonRunners.Combat;
using DungeonRunners.Combat.Behavior;
using DungeonRunners.Core;
using DungeonRunners.Data;
using DungeonRunners.Engine;

namespace DungeonRunners.Networking
{
    public partial class GameServer
    {
        private void OnMonsterAttackStarted(Monster monster, CombatTarget target, byte sessionId)
        {
            if (monster == null || target == null) return;


            RRConnection targetConn = null;
            foreach (var conn in GetConnectionInsertionOrderSnapshot())
            {
                if (conn == null || !conn.IsConnected || conn.Avatar == null) continue;
                if (conn.Avatar.Id != target.EntityId) continue;
                targetConn = conn;
                break;
            }

            if (targetConn == null && target.Monster != null)
                targetConn = FindMonsterSimulationConnection(monster);
            if (targetConn == null)
            {
                CombatRuntime.Instance.CancelMonsterPendingAttack(monster, "MON-ATTACK-no-target-connection");
                return;
            }

            if (!monster.IsAlive || CombatRuntime.Instance.PeekMonsterCurrentHPWire(monster) == 0)
            {
                CombatRuntime.Instance.CancelMonsterPendingAttack(monster, "MON-ATTACK-flush-dead");
                return;
            }
            byte useFlags = ResolveMonsterPrimaryManipulatorId(monster);
            bool useTargetAction = ShouldUseMonsterUseTargetAction(monster);
            uint combatTick = CombatRuntime.Instance.CombatTick;
            bool hasRecentDirectPlayerHit = WeaponUseRuntime.Instance.TryGetRecentDirectPlayerWeaponHit(
                target.EntityId,
                monster.EntityId,
                combatTick,
                (uint)CLIENT_DIRECT_HIT_VISIBILITY_MAX_AGE_TICKS,
                out var directHit);
            bool directPlayerWeaponHitAtCombatTick = WeaponUseRuntime.Instance.WasDirectPlayerWeaponHitAppliedAtTick(target.EntityId, monster.EntityId, combatTick);
            bool followsDirectPlayerHit = (monster.LocalAttackActionUsePending
                    && monster.LocalAttackActionUseTargetId == target.EntityId)
                || directPlayerWeaponHitAtCombatTick
                || hasRecentDirectPlayerHit;
            uint proximityAttackInputApplyTick = monster.ProximityAttackInputApplyTick;
            bool proximityAttackInput = !followsDirectPlayerHit
                && proximityAttackInputApplyTick == unchecked(combatTick + 1);
            monster.ProximityAttackInputApplyTick = 0;
            if (!monster.FollowClientVisible)
                SupersedePendingMonsterFollowWithAttack(monster, target);
            monster.AttackClientVisible = true;
            QueuePendingMonsterBehaviorUpdate(new PendingMonsterBehaviorUpdate
            {
                Kind = monster.FollowClientVisible ? PendingMonsterBehaviorKind.AttackStop : PendingMonsterBehaviorKind.Attack,
                EntityId = monster.EntityId,
                BehaviorId = monster.BehaviorId,
                ConnId = targetConn.ConnId,
                TargetEntityId = target.EntityId,
                UseFlags = useFlags,
                SessionId = sessionId,
                UseTargetAction = useTargetAction,
                AdmissionTick = proximityAttackInput
                    ? unchecked(combatTick + 2)
                    : unchecked(combatTick + 1),
                SimulationApplyTick = followsDirectPlayerHit
                    ? unchecked(combatTick + 1)
                    : proximityAttackInput
                        ? proximityAttackInputApplyTick
                        : 0u,
                ProximityAttackInput = proximityAttackInput,
                DirectPlayerHit = directHit,
                QueuedTick = _combatTick
            }, "MON-ATTACK");
            uint localApplyTick = followsDirectPlayerHit
                ? unchecked(combatTick + 1)
                : proximityAttackInput
                    ? proximityAttackInputApplyTick
                    : 0u;
            Debug.LogError($"[MON-ATTACK-QUEUE] client {(useTargetAction ? "UseTarget" : "AttackTarget2")} {monster.Name}->{target.Name} behavior={monster.BehaviorId} session={sessionId} flags={useFlags} target={target.EntityId} localApplyTick={localApplyTick} proximityInput={proximityAttackInput}");
        }

        private void OnMonsterFollowReachedNearStop(Monster monster, CombatTarget target)
        {
            if (monster == null || target == null || !monster.IsAlive || !target.IsAlive)
                return;
            RRConnection targetConn = target.Player != null ? FindConnectionByAvatarEntityId(target.EntityId) : FindMonsterSimulationConnection(monster);
            if (targetConn == null || !targetConn.IsConnected)
                return;
            uint combatTick = CombatRuntime.Instance.CombatTick;
            uint localApplyTick = CombatRuntime.Instance.NextClientEntityUpdateTick;
            WeaponUseRuntime.Instance.TryGetRecentDirectPlayerWeaponHit(
                target.EntityId,
                monster.EntityId,
                combatTick,
                (uint)CLIENT_DIRECT_HIT_VISIBILITY_MAX_AGE_TICKS,
                out var directHit);
            QueuePendingMonsterBehaviorUpdate(new PendingMonsterBehaviorUpdate
            {
                Kind = PendingMonsterBehaviorKind.AttackStop,
                EntityId = monster.EntityId,
                BehaviorId = monster.BehaviorId,
                ConnId = targetConn.ConnId,
                TargetEntityId = target.EntityId,
                SessionId = monster.AttackSessionId,
                AdmissionTick = unchecked(combatTick + 2),
                SimulationApplyTick = localApplyTick,
                DirectPlayerHit = directHit,
                QueuedTick = _combatTick
            }, "MON-ATTACK-STOP-FOLLOW-NEAR");
            Debug.LogError($"[MON-ATTACK-STOP-QUEUE] entity={monster.EntityId} target={target.EntityId} tick={combatTick} localApplyTick={localApplyTick} packetWriterTick={CombatRuntime.Instance.NextClientEntityUpdateTick} phase=follow-near sourceFunction=Follow::UpdateMoving@0x005277E0->Behavior::terminateAllActionsLocal@0x00515430");
        }

        private void HandleMonsterFollowRequested(Monster monster, CombatTarget player)
        {
            if (monster == null || player == null) return;
            uint admissionTick = unchecked(CombatRuntime.Instance.CombatTick + 2);
            uint directPlayerWeaponHitTick = monster.FollowInputDirectPlayerWeaponHitTick;
            uint playerDamageTick = monster.FollowInputPlayerDamageTick;
            uint simulationApplyTick = monster.FollowInputApplyTick == uint.MaxValue
                ? 0u
                : monster.FollowInputApplyTick;
            QueuePendingMonsterBehaviorUpdate(new PendingMonsterBehaviorUpdate
            {
                Kind = PendingMonsterBehaviorKind.Follow,
                EntityId = monster.EntityId,
                BehaviorId = monster.BehaviorId,
                TargetEntityId = player.EntityId,
                AdmissionTick = admissionTick,
                SimulationApplyTick = simulationApplyTick,
                DirectPlayerHit = new(directPlayerWeaponHitTick, 0, 0, 0),
                PlayerDamageTick = playerDamageTick,
                QueuedTick = _combatTick
            }, "MON-FOLLOW");
            Debug.LogError($"[SERVER-AGGRO] follow-broadcast {monster.Name}#{monster.EntityId} -> {player.Name}#{player.EntityId} behavior={monster.BehaviorId}");
        }

        private void SupersedePendingMonsterFollowWithAttack(Monster monster, CombatTarget target)
        {
            if (!_monsterBehaviorSchedule.CancelUnpublishedFollow(monster.EntityId, target.EntityId))
                return;
            monster.FollowInputPending = false;
            monster.FollowInputTargetId = 0;
            monster.FollowInputApplyTick = 0;
            monster.FollowInputDirectPlayerWeaponHitTick = 0;
            monster.FollowInputPlayerDamageTick = 0;
            Debug.LogError($"[MON-FOLLOW-SUPERSEDE] entity={monster.EntityId} target={target.EntityId} tick={CombatRuntime.Instance.CombatTick} replacement=AttackTarget2 sourceFunction=Behavior::doActionLocal@0x00515130");
        }

        private static byte ResolveMonsterPrimaryManipulatorId(Monster monster)
        {
            if (monster == null || !monster.UsePrimaryActiveSkillThisAttack)
                return 10;
            if (monster.PrimaryActiveSkillId != 0)
                return monster.PrimaryActiveSkillId;
            if (monster.Manipulators == null)
                return 10;

            foreach (var manipulatorEntry in monster.ManipulatorOrder)
            {
                ManipulatorData manipulator = manipulatorEntry.Value;
                if (!IsPrimaryActiveSkillManipulator(manipulator))
                    continue;
                if (TryGetManipulatorByte(manipulator, "ID", out byte id))
                    return id;
            }

            return 10;
        }

        private static bool ShouldUseMonsterUseTargetAction(Monster monster)
        {
            if (monster == null)
                return false;
            if (!monster.UsePrimaryActiveSkillThisAttack)
                return false;
            if (!string.IsNullOrWhiteSpace(monster.PrimaryActiveSkillPath))
                return true;
            if (monster.Manipulators == null)
                return false;

            foreach (var manipulatorEntry in monster.ManipulatorOrder)
            {
                ManipulatorData manipulator = manipulatorEntry.Value;
                if (IsPrimaryActiveSkillManipulator(manipulator))
                    return true;
            }

            return false;
        }

        private static bool IsPrimaryActiveSkillManipulator(ManipulatorData manipulator)
        {
            if (manipulator == null || string.IsNullOrWhiteSpace(manipulator.gcType))
                return false;

            if (!IsActiveSkillManipulatorPath(manipulator.gcType))
                return false;

            if (TryGetManipulatorBool(manipulator, "IsPrimaryAttack", out bool primaryFromManipulator))
                return primaryFromManipulator;

            var node = GCDatabase.Instance?.ResolveWithInheritance(manipulator.gcType);
            var desc = node?.GetChild("Description") ?? node;
            return desc != null && desc.GetBool("IsPrimaryAttack", false);
        }

        private static bool IsActiveSkillManipulatorPath(string gcType)
        {
            var gc = GCDatabase.Instance;
            string current = gcType;
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (!string.IsNullOrWhiteSpace(current) && visited.Add(current))
            {
                if (current.Equals("ActiveSkill", StringComparison.OrdinalIgnoreCase) ||
                    current.EndsWith(".ActiveSkill", StringComparison.OrdinalIgnoreCase))
                    return true;

                var node = gc?.Resolve(current);
                current = node?.Extends;
            }

            return false;
        }

        private static bool TryGetManipulatorByte(ManipulatorData manipulator, string property, out byte value)
        {
            value = 0;
            if (manipulator?.properties == null || !manipulator.properties.TryGetValue(property, out string text))
                return false;
            return byte.TryParse(text, out value);
        }

        private static bool TryGetManipulatorBool(ManipulatorData manipulator, string property, out bool value)
        {
            value = false;
            if (manipulator?.properties == null || !manipulator.properties.TryGetValue(property, out string text))
                return false;
            if (bool.TryParse(text, out value))
                return true;
            if (text == "1")
            {
                value = true;
                return true;
            }
            if (text == "0")
            {
                value = false;
                return true;
            }
            return false;
        }

        private void QueuePendingMonsterBehaviorUpdate(PendingMonsterBehaviorUpdate update, string packetName)
        {
            bool followBroadcast = update.Kind == PendingMonsterBehaviorKind.Follow;
            if (update.EntityId == 0 || update.BehaviorId == 0 || (update.ConnId == 0 && !followBroadcast))
                return;
            Monster updateMonster = CombatRuntime.Instance.GetMonster(update.EntityId);
            if (string.IsNullOrWhiteSpace(update.InstanceKey))
                update.InstanceKey = RoomRuntime.NormalizeInstanceKey(updateMonster?.InstanceKey);
            if (updateMonster == null || !CombatRuntime.Instance.MatchesInstance(updateMonster, update.InstanceKey))
                return;
            if (_monsterBehaviorSchedule.Enqueue(update) && VerboseMonsterDiag)
                Debug.LogError($"[MON-BEHAVIOR-QUEUE] packet={packetName} entity={update.EntityId} behavior={update.BehaviorId} kind={update.Kind} instance='{update.InstanceKey}' conn={update.ConnId} target={update.TargetEntityId} queuedTick={update.QueuedTick}");
        }

        private bool IsPendingMonsterBehaviorInputCurrent(PendingMonsterBehaviorUpdate update)
        {
            Monster monster = CombatRuntime.Instance.GetMonster(update.EntityId);
            if (monster == null
                || string.IsNullOrWhiteSpace(update.InstanceKey)
                || !CombatRuntime.Instance.MatchesInstance(monster, update.InstanceKey))
                return false;
            if (update.TargetEntityId != 0)
            {
                CombatRuntime.Instance.TryGetCombatTarget(update.TargetEntityId, out CombatTarget target);
                if (target == null
                    || !string.Equals(
                        RoomRuntime.NormalizeInstanceKey(target.InstanceKey),
                        RoomRuntime.NormalizeInstanceKey(update.InstanceKey),
                        StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            if (update.ConnId == 0)
                return true;
            return _connections.TryGetValue(update.ConnId, out RRConnection conn)
                && IsPendingConnectionInstanceCurrent(conn, update.InstanceKey);
        }

        private readonly MonsterBehaviorSchedule _monsterBehaviorSchedule = new();

        private void ApplyPendingMonsterBehaviorInputs(uint simulationTick)
        {
            if (!_monsterBehaviorSchedule.HasPending)
                return;

            _monsterBehaviorSchedule.Apply(simulationTick, IsPendingMonsterBehaviorInputCurrent,
                CommitPendingMonsterBehaviorInput,
                static (entityId, tick) => CombatRuntime.Instance.ReleaseDeferredMonsterTargetScanMessage(entityId, tick));
        }

        private bool CommitPendingMonsterBehaviorInput(
            PendingMonsterBehaviorUpdate update, uint simulationTick, MonsterBehaviorAdmission admission)
        {
            var runtime = CombatRuntime.Instance;
            Monster monster = runtime.GetMonster(update.EntityId);
            bool committed;
            switch (update.Kind)
            {
                case PendingMonsterBehaviorKind.Follow:
                    runtime.TryGetCombatTarget(update.TargetEntityId, out CombatTarget followTarget);
                    committed = runtime.CommitMonsterFollowBehaviorInput(monster, followTarget, simulationTick);
                    if (committed)
                    {
                        string writerTick = update.WireSimulationApplyTick == 0 ? "pending" : update.WireSimulationApplyTick.ToString();
                        Debug.LogError($"[MON-FOLLOW-SIM] committed {monster.Name}#{monster.EntityId} target={update.TargetEntityId} session={update.SessionId} playerDamageTick={update.PlayerDamageTick} simulationTick={simulationTick} packetWriterTick={writerTick} wireOrder={update.WireOrder} wireGeneration={update.BehaviorGenerationAtWire} wireCurrent={update.BehaviorCurrentAtWire} wirePending={update.BehaviorPendingAtWire} wireInterruptLocked={update.BehaviorInterruptLockedAtWire} phase=before-entities sourceFunction=ClientEntityManager::update@0x005D9E30->ClientEntityManager::processMessage@0x005DA460->Behavior::processUpdate@0x00515620->Follow::start@0x00526F70");
                    }
                    break;
                case PendingMonsterBehaviorKind.AttackStop:
                    committed = runtime.CommitMonsterAttackStopBehaviorInput(monster, update.SessionId, simulationTick);
                    if (committed)
                        Debug.LogError($"[MON-ATTACK-STOP-SIM] committed {monster.Name}#{monster.EntityId} session={update.SessionId} simulationTick={simulationTick} packetWriterTick={update.WireSimulationApplyTick} wireOrder={update.WireOrder} wireGeneration={update.BehaviorGenerationAtWire} wireCurrent={update.BehaviorCurrentAtWire} wirePending={update.BehaviorPendingAtWire} wireInterruptLocked={update.BehaviorInterruptLockedAtWire} phase=before-entities sourceFunction=ClientEntityManager::update@0x005D9E30->ClientEntityManager::processMessage@0x005DA460->Behavior::processUpdate@0x00515620");
                    break;
                default:
                    runtime.TryGetCombatTarget(update.TargetEntityId, out CombatTarget attackTarget);
                    committed = admission == MonsterBehaviorAdmission.Local
                        ? runtime.CommitMonsterAttackActionInput(monster, attackTarget, update.SessionId, simulationTick, update.ProximityAttackInput, update.UseTargetAction)
                        : runtime.CommitMonsterAttackActionWireInput(monster, attackTarget, update.SessionId, simulationTick,
                            update.UseTargetAction ? update.UseFlags : (byte?)null);
                    if (admission == MonsterBehaviorAdmission.WireAfterLocal)
                    {
                        if (committed)
                            Debug.LogError($"[MON-ATTACK-WIRE-SIM] committed {monster.Name}#{monster.EntityId} target={update.TargetEntityId} session={update.SessionId} simulationTick={simulationTick} packetWriterTick={update.WireSimulationApplyTick} phase=before-entities sourceFunction=ClientEntityManager::update@0x005D9E30->ClientEntityManager::processMessage@0x005DA460->Behavior::processUpdate@0x00515620");
                        return committed;
                    }
                    if (committed)
                        Debug.LogError($"[MON-ATTACK-SIM] committed {monster.Name}#{monster.EntityId} target={update.TargetEntityId} session={update.SessionId} simulationTick={simulationTick} packetWriterTick={update.WireSimulationApplyTick} wireOrder={update.WireOrder} wireGeneration={update.BehaviorGenerationAtWire} wireCurrent={update.BehaviorCurrentAtWire} wirePending={update.BehaviorPendingAtWire} wireInterruptLocked={update.BehaviorInterruptLockedAtWire} phase=before-entities sourceFunction=ClientEntityManager::update@0x005D9E30->ClientEntityManager::processMessage@0x005DA460->Behavior::processUpdate@0x00515620");
                    break;
            }

            MonsterBehavior2 behavior = monster?.Behavior;
            Debug.LogError($"[MON-BEHAVIOR-ADMISSION] committed={committed} kind={update.Kind} entity={update.EntityId} target={update.TargetEntityId} session={update.SessionId} packetWriterTick={update.WireSimulationApplyTick} messageOrder={update.WireMessageOrder} simulationApplyTick={simulationTick} phase=before-entities beforeGeneration={update.BehaviorGenerationAtWire} beforeCurrent={update.BehaviorCurrentAtWire} beforeAlternate={update.BehaviorAlternateAtWire} beforePending={update.BehaviorPendingAtWire} beforeInterruptLocked={update.BehaviorInterruptLockedAtWire} afterGeneration={behavior?.ActionGeneration ?? 0} afterCurrent={behavior?.CurrentAction ?? MonsterBehavior2.ActionSlot.None} afterAlternate={behavior?.AlternateAction ?? MonsterBehavior2.ActionSlot.None} afterPending={behavior?.PendingAction ?? MonsterBehavior2.ActionSlot.None} afterInterruptLocked={behavior?.CurrentActionInterruptLocked ?? false} sourceFunction=ClientEntityManager::processMessage@0x005DA460->Behavior::processUpdate@0x00515620");
            return committed;
        }

        private int? FindMonsterBehaviorOwner(PendingMonsterBehaviorUpdate update)
        {
            return (update.ConnId != 0
                ? _connections.GetValueOrDefault(update.ConnId)
                : FindConnectionByAvatarEntityId(update.TargetEntityId))?.ConnId;
        }

        private void MarkPendingMonsterBehaviorMessagesFlushed(
            RRConnection conn, IReadOnlyList<byte[]> messages, uint packetWriterTick)
        {
            if (!_monsterBehaviorSchedule.HasPending || conn == null || messages == null)
                return;

            for (int messageIndex = 0; messageIndex < messages.Count; messageIndex++)
            {
                if (MonsterBehaviorMessage.TryRead(messages[messageIndex], out var message)
                    && _monsterBehaviorSchedule.TryRecordWireMessage(
                        message, conn.ConnId, checked((uint)messageIndex + 1u), FindMonsterBehaviorOwner, out var update))
                {
                    Debug.LogError($"[MON-BEHAVIOR-WIRE-ORDER] kind={update.Kind} entity={update.EntityId} target={update.TargetEntityId} session={update.SessionId} conn={conn.ConnId} packetWriterTick={packetWriterTick} messageIndex={messageIndex}");
                }
            }
        }

        private void MarkPendingMonsterBehaviorPacketsFlushed(uint packetWriterTick)
        {
            if (_monsterBehaviorSchedule.HasPending)
                _monsterBehaviorSchedule.RecordWriterFlush(packetWriterTick, OnMonsterBehaviorWriterFlush);
        }

        private static void OnMonsterBehaviorWriterFlush(ref PendingMonsterBehaviorUpdate update, uint pendingOrder)
        {
            Monster monster = CombatRuntime.Instance.GetMonster(update.EntityId);
            MonsterBehavior2 behavior = monster?.Behavior;
            update.BehaviorGenerationAtWire = behavior?.ActionGeneration ?? 0;
            update.BehaviorCurrentAtWire = behavior?.CurrentAction ?? MonsterBehavior2.ActionSlot.None;
            update.BehaviorAlternateAtWire = behavior?.AlternateAction ?? MonsterBehavior2.ActionSlot.None;
            update.BehaviorPendingAtWire = behavior?.PendingAction ?? MonsterBehavior2.ActionSlot.None;
            update.BehaviorInterruptLockedAtWire = behavior?.CurrentActionInterruptLocked ?? false;

            if (update.Kind == PendingMonsterBehaviorKind.Follow
                && monster != null
                && monster.FollowInputPending
                && monster.FollowInputTargetId == update.TargetEntityId
                && (monster.FollowInputApplyTick == uint.MaxValue
                    || (!update.SimulationApplied && monster.FollowInputApplyTick != update.SimulationApplyTick)))
                monster.FollowInputApplyTick = update.SimulationApplyTick;

            Debug.LogError($"[MON-BEHAVIOR-WIRE] flushed order={update.WireOrder} pendingOrder={pendingOrder} wireConn={update.WireConnId} wireMessageOrder={update.WireMessageOrder} kind={update.Kind} entity={update.EntityId} target={update.TargetEntityId} session={update.SessionId} playerDamageTick={update.PlayerDamageTick} packetWriterTick={update.WireSimulationApplyTick} simulationApplyTick={update.SimulationApplyTick} wireSimulationApplyTick={update.WireSimulationApplyTick} generation={update.BehaviorGenerationAtWire} current={update.BehaviorCurrentAtWire} alternate={update.BehaviorAlternateAtWire} pending={update.BehaviorPendingAtWire} interruptLocked={update.BehaviorInterruptLockedAtWire} phase=before-entities sourceFunction=ServerEntityManager::update@0x005DEB90->ServerEntityManager::updateClients@0x005DF010");
        }

    }
}
