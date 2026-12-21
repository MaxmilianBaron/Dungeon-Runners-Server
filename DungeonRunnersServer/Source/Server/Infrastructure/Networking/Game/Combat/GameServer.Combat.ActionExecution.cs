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
    private void ApplyPendingPlayerUseTargetActionInputs(uint simulationTick)
    {
        if (_pendingPlayerUseTargetActionInputs.Count == 0)
            return;

        var pending = new List<PendingPlayerUseTargetActionInput>(_pendingPlayerUseTargetActionInputs.Count);
        pending.AddRange(_pendingPlayerUseTargetActionInputs);
        _pendingPlayerUseTargetActionInputs.Clear();
        foreach (PendingPlayerUseTargetActionInput queuedInput in pending)
        {
            PendingPlayerUseTargetActionInput input = queuedInput;
            if (!IsPendingClientActionMessageSelected(input.ConnId, input.PacketWriterTick, input.WireMessageIndex)
                || !input.PacketSent
                || input.SimulationApplyTick == 0
                || simulationTick < input.SimulationApplyTick)
            {
                _pendingPlayerUseTargetActionInputs.Add(input);
                continue;
            }
            if (!_connections.TryGetValue(input.ConnId, out RRConnection conn)
                || conn == null
                || !conn.IsConnected
                || !conn.IsSpawned)
            {
                Debug.LogError($"[PLAYER-ACTION-APPLY-SKIP] action=UseTarget conn={input.ConnId} target={input.TargetId} monster={input.MonsterEntityId} packetWriterTick={input.PacketWriterTick} simulationApplyTick={simulationTick} reason=connection-unavailable");
                continue;
            }
            if (!IsPendingPlayerUseTargetInputAdmissionCurrent(input, conn))
            {
                Debug.LogError($"[PLAYER-ACTION-APPLY-SKIP] action=UseTarget conn={input.ConnId} target={input.TargetId} monster={input.MonsterEntityId} admissionSequence={input.AdmissionSequence} instance='{input.InstanceKey}' packetWriterTick={input.PacketWriterTick} simulationApplyTick={simulationTick} reason=stale-instance");
                continue;
            }
            Combat.Monster monster = CombatRuntime.Instance.GetMonster(input.MonsterEntityId);
            RRConnection targetPlayer = input.TargetPlayerConnId != 0 && _connections.TryGetValue(input.TargetPlayerConnId, out RRConnection resolvedTargetPlayer)
                ? resolvedTargetPlayer
                : null;
            bool monsterAvailable = monster != null
                && monster.IsAlive
                && CombatRuntime.Instance.PeekMonsterCurrentHPWire(monster) != 0;
            bool playerAvailable = targetPlayer != null && IsPvpActionTargetAvailable(conn, targetPlayer, input.UseFlags);
            bool gnomeAvailable = input.GnomeEntityId != 0 && IsBlingGnomeSkillTargetAvailable(conn, input.UseFlags, input.TargetId);
            if (!monsterAvailable && !playerAvailable && !gnomeAvailable)
            {
                RejectUnavailablePlayerUseTargetAction(conn, input, monster, simulationTick, "apply-target-unavailable");
                continue;
            }
            try
            {
                if (_clientActionInputs.IsAdmitting && ResolveCanonicalUnitFollowClientViewer(conn) == null)
                    input.UnitFollowClientWaitThroughOrdinal = conn.UnitFollowClientReceivedOrdinal;
                if (!HasCurrentPlayerBehaviorSlot(conn))
                {
                    DiscardPendingUseTargetBehaviorAction(conn, "incoming-UseTarget-starts-current");
                    DiscardPendingPlayerUsePositionWeaponBehaviorAction(conn, "incoming-UseTarget-starts-current");
                    DiscardPendingPlayerSpellBehaviorAction(conn, 0, "incoming-UseTarget-starts-current");
                    DiscardPendingSelfCastBehaviorAction(conn);
                }
                bool hadActiveUseTarget = conn.HasActiveUseTarget;
                int inputAdmissionTick = !hadActiveUseTarget
                    && input.UseFlags < 100
                    && input.PacketWriterTick > 0
                    && input.SimulationApplyTick == simulationTick
                    ? unchecked((int)input.PacketWriterTick)
                    : 0;
                if (gnomeAvailable)
                {
                    HandlePlayerUseBlingGnome(conn, input.ComponentId, input.ResponseId, input.ManipulatorId, input.UseFlags, input.TargetId,
                        unitFollowClientWaitThroughOverride: input.UnitFollowClientWaitThroughOrdinal);
                }
                else if (targetPlayer != null)
                {
                    HandlePlayerAttackPlayer(
                        conn,
                        input.ComponentId,
                        input.ResponseId,
                        input.ManipulatorId,
                        input.UseFlags,
                        input.TargetId,
                        targetPlayer,
                        mirrorAdmissionTicks: 0,
                        unitFollowClientWaitThroughOverride: input.UnitFollowClientWaitThroughOrdinal,
                        inputAdmissionTick: inputAdmissionTick);
                }
                else
                {
                    HandlePlayerAttackMonster(
                        conn,
                        input.ComponentId,
                        input.ResponseId,
                        input.ManipulatorId,
                        input.UseFlags,
                        input.TargetId,
                        monster,
                        mirrorAdmissionTicks: 0,
                        unitFollowClientWaitThroughOverride: input.UnitFollowClientWaitThroughOrdinal,
                        inputAdmissionTick: inputAdmissionTick);
                }
                bool startedCurrentUseTarget = !hadActiveUseTarget
                    && conn.HasActiveUseTarget
                    && conn.ActiveUseTargetId == input.TargetId
                    && conn.ActiveUseTargetPlayerConnId == input.TargetPlayerConnId
                    && conn.ActiveUseTargetComponentId == input.ComponentId
                    && conn.ActiveUseTargetFlags == input.UseFlags
                    && conn.ActiveUseTargetSessionId == input.ManipulatorId;
                if (startedCurrentUseTarget)
                {
                    conn.ActiveUseTargetActionSequence = input.AdmissionSequence;
                    ProcessPlayerUseTargetStart(conn, simulationTick);
                    if (conn.UseTargetMovingActive && conn.UseTargetMovingMoverStarted)
                        conn.UseTargetMovingBeforeUpdateTick = simulationTick;
                    if (input.UseFlags < 100 && conn.Avatar != null && conn.Avatar.Id > 0)
                        Combat.WeaponUseRuntime.Instance.ProcessPlayerUseTargetInput((uint)conn.Avatar.Id, simulationTick);
                }
                else if (conn.HasPendingUseTargetAction
                    && conn.PendingUseTargetActionId == input.TargetId
                    && conn.PendingUseTargetComponentId == input.ComponentId
                    && conn.PendingUseTargetFlags == input.UseFlags
                    && conn.PendingUseTargetSessionId == input.ManipulatorId)
                {
                    conn.PendingUseTargetActionSequence = input.AdmissionSequence;
                }
                Debug.LogError($"[PLAYER-ACTION-APPLY] action=UseTarget conn={input.ConnId} component={input.ComponentId} manip={input.ManipulatorId} target={input.TargetId} receivedTick={input.ReceivedTick} packetWriterTick={input.PacketWriterTick} simulationApplyTick={simulationTick} unitFollowClientWaitThroughOrdinal={input.UnitFollowClientWaitThroughOrdinal} sameProcessStart={startedCurrentUseTarget} phase=before-entities sourceFunction=ClientEntityManager::update@0x005D9E30->ClientEntityManager::processMessage@0x005DA460->Behavior::processUpdate@0x00515620");
            }
            catch (Exception ex)
            {
                Debug.LogError($"[PLAYER-ACTION-APPLY-ERROR] action=UseTarget conn={input.ConnId} target={input.TargetId} monster={input.MonsterEntityId} packetWriterTick={input.PacketWriterTick} simulationApplyTick={simulationTick} error={ex.Message}\n{ex.StackTrace}");
            }
        }
    }

    private bool HasCurrentPlayerBehaviorAction(RRConnection conn, uint playerEntityId)
    {
        return conn != null
            && (HasCurrentPlayerBehaviorSlot(conn)
                || HasPendingSelfCastBehaviorAction(conn)
                || Combat.WeaponUseRuntime.Instance.HasActivePlayerWeaponAction(playerEntityId));
    }

    private bool ApplyPendingPlayerUsePositionWeaponActionInput(
        PendingPlayerUsePositionWeaponActionInput input,
        uint simulationTick)
    {
        if (!_connections.TryGetValue(input.ConnId, out RRConnection conn)
            || conn == null
            || !conn.IsConnected
            || !conn.IsSpawned)
        {
            Debug.LogError($"[PLAYER-ACTION-APPLY-SKIP] action=UsePositionWeapon conn={input.ConnId} session={input.SessionId} packetWriterTick={input.PacketWriterTick} simulationApplyTick={simulationTick} reason=connection-unavailable");
            return false;
        }
        if (!IsPendingConnectionInstanceCurrent(conn, input.InstanceKey))
        {
            Debug.LogError($"[PLAYER-ACTION-APPLY-SKIP] action=UsePositionWeapon conn={input.ConnId} session={input.SessionId} instance='{input.InstanceKey}' packetWriterTick={input.PacketWriterTick} simulationApplyTick={simulationTick} reason=stale-instance");
            return false;
        }
        if (!conn.Knockback.AcceptsPendingAction(input.ResponseId))
            return false;
        PlayerState state = GetPlayerState(conn.ConnId.ToString());
        if (state == null || conn.Avatar == null || conn.Avatar.Id <= 0)
            return false;
        if (_clientActionInputs.IsAdmitting && ResolveCanonicalUnitFollowClientViewer(conn) == null)
            input.FollowClientRecordsAtAdmission = conn.UnitFollowClientMovementSamples.Count;
        bool behaviorSlotBusy = HasCurrentPlayerBehaviorSlot(conn)
            || Combat.WeaponUseRuntime.Instance.HasActivePlayerWeaponAction((uint)conn.Avatar.Id);
        if (behaviorSlotBusy)
        {
            ClearZoneSpawnInvulnerability(conn, $"ACTION-0x51 manipulator={input.ManipulatorId}");
            AdmitPlayerUsePositionBehaviorAction(
                conn,
                new PendingPlayerUsePositionBehaviorAction
                {
                    ConnId = input.ConnId,
                    InstanceKey = input.InstanceKey,
                    ComponentId = input.ComponentId,
                    SessionId = input.SessionId,
                    ManipulatorId = input.ManipulatorId,
                    TargetFixedX = input.TargetFixedX,
                    TargetFixedY = input.TargetFixedY,
                    TargetFixedZ = input.TargetFixedZ,
                    ReceivedTick = input.ReceivedTick,
                    PacketWriterTick = input.PacketWriterTick,
                    WireMessageIndex = input.WireMessageIndex,
                    SourceSequence = input.AdmissionSequence,
                    FollowClientRecordsAtAdmission = input.FollowClientRecordsAtAdmission,
                    WeaponAction = true
                },
                simulationTick);
            return true;
        }
        bool used = Combat.WeaponUseRuntime.Instance.RegisterUsePosition(
            conn.ConnId.ToString(),
            state,
            conn,
            input.ComponentId,
            input.SessionId,
            input.ManipulatorId,
            input.TargetFixedX,
            input.TargetFixedY,
            input.TargetFixedZ,
            simulationTick);
        if (!used)
        {
            Debug.LogError($"[PLAYER-ACTION-APPLY-SKIP] action=UsePositionWeapon conn={input.ConnId} session={input.SessionId} manipulator={input.ManipulatorId} simulationApplyTick={simulationTick} reason=manipulator-use-failed sourceFunction=UsePosition::CheckInitUse@0x00547850->UsePosition::validateManipulator@0x00547760->MeleeWeapon::use@0x00591810");
            return false;
        }
        ClearZoneSpawnInvulnerability(conn, $"ACTION-0x51 manipulator={input.ManipulatorId}");
        AdmitPlayerUsePositionBehaviorAction(
            conn,
            new PendingPlayerUsePositionBehaviorAction
            {
                ConnId = input.ConnId,
                InstanceKey = input.InstanceKey,
                ComponentId = input.ComponentId,
                SessionId = input.SessionId,
                ManipulatorId = input.ManipulatorId,
                TargetFixedX = input.TargetFixedX,
                TargetFixedY = input.TargetFixedY,
                TargetFixedZ = input.TargetFixedZ,
                ReceivedTick = input.ReceivedTick,
                PacketWriterTick = input.PacketWriterTick,
                WireMessageIndex = input.WireMessageIndex,
                SourceSequence = input.AdmissionSequence,
                FollowClientRecordsAtAdmission = input.FollowClientRecordsAtAdmission,
                WeaponAction = true
            },
            simulationTick);
        return true;
    }

    private void AdmitPositionSpell(
        PendingSpell pending,
        uint simulationTick)
    {
        RRConnection conn = pending.Conn;
        if (conn == null
            || !conn.IsConnected
            || !conn.IsSpawned
            || pending.State == null
            || pending.Spell == null
            || !IsPendingConnectionInstanceCurrent(conn, pending.InstanceKey))
        {
            if (pending.ProjectileSubEntityRegistered)
                CombatRuntime.Instance.RemoveClientSubEntity(ClientSubEntityKind.PlayerSpellProjectile, pending.Sequence, pending.InstanceKey);
            Debug.LogError($"[SPELL-ACTION-APPLY-SKIP] conn={conn?.ConnId ?? 0} sequence={pending.Sequence} session={pending.ActionResponseSessionId} simulationApplyTick={simulationTick} reason=runtime-unavailable");
            return;
        }
        if (!conn.Knockback.AcceptsPendingAction(pending.ActionResponseId))
        {
            if (pending.ProjectileSubEntityRegistered)
                CombatRuntime.Instance.RemoveClientSubEntity(ClientSubEntityKind.PlayerSpellProjectile, pending.Sequence, pending.InstanceKey);
            Debug.LogError($"[SPELL-ACTION-APPLY-SKIP] conn={conn.ConnId} sequence={pending.Sequence} session={pending.ActionResponseSessionId} simulationApplyTick={simulationTick} reason=stale-generation");
            return;
        }
        if (pending.State.CurrentHPWire == 0)
        {
            SendUsePositionActionFailure(conn, pending.ComponentId, pending.ActionResponseId, "caster-dead");
            return;
        }
        if (!Combat.SpellDatabase.TryValidatePlayerUsePositionRuntime(pending.Spell, out string positionRuntimeReason))
        {
            if (pending.ProjectileSubEntityRegistered)
                CombatRuntime.Instance.RemoveClientSubEntity(ClientSubEntityKind.PlayerSpellProjectile, pending.Sequence, pending.InstanceKey);
            SkillEffectTracker.RecordPlayerGraph(conn.Avatar != null ? (uint)conn.Avatar.Id : 0u, 0, pending.Spell.SkillId, pending.Spell.TargetType, pending.Spell.OrderedEffects?.Count ?? 0, "rejected", positionRuntimeReason, simulationTick);
            SendUsePositionActionFailure(conn, pending.ComponentId, pending.ActionResponseId, positionRuntimeReason ?? "unsupported-player-position-runtime");
            Debug.LogError($"[SPELL-ACTION-APPLY-SKIP] conn={conn.ConnId} sequence={pending.Sequence} session={pending.ActionResponseSessionId} manipulator={pending.UseFlags} simulationApplyTick={simulationTick} reason={positionRuntimeReason ?? "unsupported-player-position-runtime"} resourceCommit=False sourceFunction=UsePosition::validateManipulator@0x00547760->ActiveSkill::validateUse@0x00538710");
            return;
        }
        if (_clientActionInputs.IsAdmitting && ResolveCanonicalUnitFollowClientViewer(conn) == null)
            pending.FollowClientRecordsAtAdmission = conn.UnitFollowClientMovementSamples.Count;
        if (!IsSpellPositionWithinServerRangeFixed(
                conn,
                pending.Spell,
                pending.AimFixedX,
                pending.AimFixedY,
                pending.ActionAimFixedZ,
                out int distanceF32,
                out int allowedRangeF32))
        {
            if (pending.ProjectileSubEntityRegistered)
                CombatRuntime.Instance.RemoveClientSubEntity(ClientSubEntityKind.PlayerSpellProjectile, pending.Sequence, pending.InstanceKey);
            Debug.LogError($"[SPELL-ACTION-APPLY-SKIP] conn={conn.ConnId} sequence={pending.Sequence} session={pending.ActionResponseSessionId} manipulator={pending.UseFlags} simulationApplyTick={simulationTick} distanceF32={distanceF32} rangeF32={allowedRangeF32} reason=check-init-use-failed sourceFunction=UsePosition::CheckInitUse@0x00547850");
            return;
        }
        AdmitPlayerUsePositionBehaviorAction(
            conn,
            new PendingPlayerUsePositionBehaviorAction
            {
                ConnId = conn.ConnId,
                InstanceKey = pending.InstanceKey,
                ComponentId = pending.ComponentId,
                SessionId = pending.ActionResponseSessionId,
                ManipulatorId = pending.UseFlags,
                TargetFixedX = pending.AimFixedX,
                TargetFixedY = pending.AimFixedY,
                TargetFixedZ = pending.ActionAimFixedZ,
                ReceivedTick = pending.ActionReceiveTick,
                PacketWriterTick = pending.ActionResponseWriterTick,
                WireMessageIndex = pending.ActionResponseWireMessageIndex,
                SourceSequence = pending.Sequence,
                FollowClientRecordsAtAdmission = pending.FollowClientRecordsAtAdmission,
                SpellInput = pending
            },
            simulationTick);
    }

    private bool StartPositionSpell(PendingSpell pending, uint simulationTick, bool promoted)
    {
        // A queued UsePosition can be replaced without ever reaching ActiveSkill::use.
        // Promotion happens in the behavior update, after the current skill update.
        RRConnection conn = pending.Conn;
        pending.SchedulePositionCast(simulationTick, promoted);
        if (!CommitPendingActiveSkillUse(ref pending, unchecked((int)simulationTick)))
        {
            Debug.LogError($"[SPELL-ACTION-APPLY-SKIP] conn={conn.ConnId} sequence={pending.Sequence} session={pending.ActionResponseSessionId} manipulator={pending.UseFlags} simulationApplyTick={simulationTick} reason=manipulator-use-failed sourceFunction=UsePosition::validateManipulator@0x00547760->ActiveSkill::use@0x00538DD0");
            return false;
        }
        ClearZoneSpawnInvulnerability(conn, $"ACTION-0x51 manipulator={pending.UseFlags}");
        _pendingSpells.Enqueue(pending);
        Debug.LogError($"[SPELL-ACTION-APPLY] conn={conn.ConnId} sequence={pending.Sequence} session={pending.ActionResponseSessionId} manipulator={pending.UseFlags} packetWriterTick={pending.ActionResponseWriterTick} simulationApplyTick={simulationTick} messageIndex={pending.ActionResponseWireMessageIndex} admissionSequence={pending.ActionAdmissionSequence} fireTick={pending.FireTick} dueTick={pending.DueTick} sourceFunction=ClientEntityManager::update@0x005D9E30->UsePosition::CheckInitUse@0x00547850->ActiveSkill::use@0x00538DD0");
        return true;
    }

    private void ApplyPendingPlayerUsePositionActionInputs(uint simulationTick)
    {
        var admissions = new List<PendingPlayerUsePositionAdmission>();
        if (_pendingPlayerUsePositionWeaponActionInputs.Count > 0)
        {
            var weaponInputs = new List<PendingPlayerUsePositionWeaponActionInput>(_pendingPlayerUsePositionWeaponActionInputs);
            _pendingPlayerUsePositionWeaponActionInputs.Clear();
            for (int inputIndex = 0; inputIndex < weaponInputs.Count; inputIndex++)
            {
                PendingPlayerUsePositionWeaponActionInput input = weaponInputs[inputIndex];
                if (!IsPendingClientActionMessageSelected(input.ConnId, input.PacketWriterTick, input.WireMessageIndex)
                    || !input.PacketSent
                    || input.SimulationApplyTick == 0
                    || simulationTick < input.SimulationApplyTick)
                {
                    _pendingPlayerUsePositionWeaponActionInputs.Add(input);
                    continue;
                }
                admissions.Add(new PendingPlayerUsePositionAdmission
                {
                    Sequence = input.AdmissionSequence,
                    WeaponAction = true,
                    WeaponInput = input
                });
            }
        }
        int pendingSpellCount = _pendingSpells.Count;
        for (int pendingIndex = 0; pendingIndex < pendingSpellCount; pendingIndex++)
        {
            if (!_pendingSpells.TryDequeue(out PendingSpell pending))
                break;
            if (IsPendingClientActionMessageSelected(pending.Conn?.ConnId ?? 0, pending.ActionResponseWriterTick, pending.ActionResponseWireMessageIndex)
                && !pending.ActionAdmissionApplied
                && !pending.AwaitingActionResponsePacket
                && pending.ActionAdmissionSequence > 0
                && pending.ActionResponseSimulationApplyTick > 0
                && simulationTick >= pending.ActionResponseSimulationApplyTick)
            {
                admissions.Add(new PendingPlayerUsePositionAdmission
                {
                    Sequence = pending.ActionAdmissionSequence,
                    WeaponAction = false,
                    SpellInput = pending
                });
                continue;
            }
            _pendingSpells.Enqueue(pending);
        }
        admissions.Sort((left, right) => left.Sequence.CompareTo(right.Sequence));
        for (int admissionIndex = 0; admissionIndex < admissions.Count; admissionIndex++)
        {
            PendingPlayerUsePositionAdmission admission = admissions[admissionIndex];
            if (admission.WeaponAction)
            {
                ApplyPendingPlayerUsePositionWeaponActionInput(admission.WeaponInput, simulationTick);
                continue;
            }
            AdmitPositionSpell(admission.SpellInput, simulationTick);
        }
    }

    internal static bool CanCancelPositionAction(RRConnection conn, uint tick) =>
        conn.UsePositionActionMirrored && (conn.UsePositionWeaponAction
            || conn.UsePositionActionBusyUntilTick == 0 || tick >= conn.UsePositionActionBusyUntilTick - 1);

    private void ApplyPendingPlayerCancelActionInputs(uint simulationTick)
    {
        if (_pendingPlayerCancelActionInputs.Count == 0)
            return;

        var pending = new List<PendingPlayerCancelActionInput>(_pendingPlayerCancelActionInputs.Count);
        pending.AddRange(_pendingPlayerCancelActionInputs);
        _pendingPlayerCancelActionInputs.Clear();
        foreach (PendingPlayerCancelActionInput input in pending)
        {
            if (!IsPendingClientActionMessageSelected(input.ConnId, input.PacketWriterTick, input.MessageIndex))
            {
                _pendingPlayerCancelActionInputs.Add(input);
                continue;
            }
            if (!_connections.TryGetValue(input.ConnId, out RRConnection conn)
                || conn == null
                || !conn.IsConnected
                || !conn.IsSpawned)
            {
                Debug.LogError($"[PLAYER-ACTION-APPLY-SKIP] action=Cancel conn={input.ConnId} component={input.ComponentId} session={input.SessionId} receivedTick={input.ReceivedTick} packetWriterTick={input.PacketWriterTick} simulationApplyTick={simulationTick} reason=connection-unavailable");
                continue;
            }
            if (!IsPendingConnectionInstanceCurrent(conn, input.InstanceKey))
            {
                Debug.LogError($"[PLAYER-ACTION-APPLY-SKIP] action=Cancel conn={input.ConnId} component={input.ComponentId} session={input.SessionId} instance='{input.InstanceKey}' receivedTick={input.ReceivedTick} packetWriterTick={input.PacketWriterTick} simulationApplyTick={simulationTick} reason=stale-instance");
                continue;
            }
            if (!input.PacketSent
                || input.SimulationApplyTick == 0
                || simulationTick < input.SimulationApplyTick)
            {
                _pendingPlayerCancelActionInputs.Add(input);
                continue;
            }

            bool hadPendingUseTarget = conn.HasPendingUseTargetAction;
            ushort pendingTargetId = conn.PendingUseTargetActionId;
            bool hadActiveUseTarget = conn.HasActiveUseTarget;
            bool hadActionMirroredMovement = ActionMirroredMoveToPointOwnsUnitMover(conn);
            bool hadActiveWeaponTarget = Combat.WeaponUseRuntime.Instance.GetActiveTarget(conn.ConnId.ToString()) != null;
            bool activeWeaponChild = conn.Avatar != null
                && conn.Avatar.Id > 0
                && Combat.WeaponUseRuntime.Instance.HasActivePlayerWeaponAction((uint)conn.Avatar.Id);
            int pendingUsePositionCleared = DiscardPendingPlayerUsePositionWeaponBehaviorAction(
                conn,
                "CANCEL-ACTION-process-update");
            DiscardPendingUseTargetBehaviorAction(conn, "CANCEL-ACTION-process-update");
            DiscardPendingSelfCastBehaviorAction(conn);
            int pendingSpellCleared = DiscardPendingPlayerSpellBehaviorAction(
                conn,
                0,
                "CANCEL-ACTION-process-update");
            // Releasing repeat input clears the queued cast. The current spell still owns
            // movement until its last animation frame, including after projectile release.
            bool stoppedUsePosition = CanCancelPositionAction(conn, simulationTick);
            if (RngLedger.TraceHealthTicks && conn.UsePositionActionMirrored)
                Console.WriteLine($"[HEALTH-CANCEL] tick={simulationTick} entity={conn.SpawnedAvatarId} cast={conn.UsePositionActionSessionId} stopped={stoppedUsePosition}");
            byte stoppedUsePositionSession = conn.UsePositionActionSessionId;
            uint peerUsePositionTerminationTick = simulationTick;
            if (stoppedUsePosition
                && conn.Avatar != null
                && conn.Avatar.Id > 0
                && Combat.WeaponUseRuntime.Instance.TryGetUsePositionNaturalTerminationTick(
                    (uint)conn.Avatar.Id,
                    out uint weaponTerminationTick)
                && weaponTerminationTick > peerUsePositionTerminationTick)
                peerUsePositionTerminationTick = weaponTerminationTick;
            if (stoppedUsePosition)
            {
                StopPlayerUsePositionAction(
                    conn,
                    simulationTick,
                    true,
                    "CANCEL-ACTION-process-update",
                    peerCancelPacketOwnsTermination: true);
                ArmPeerUsePositionTermination(conn, stoppedUsePositionSession, peerUsePositionTerminationTick);
            }
            if (activeWeaponChild && hadActiveUseTarget)
            {
                Combat.WeaponUseRuntime.Instance.CancelConnectionUseTargetIntent(
                    conn.ConnId.ToString(),
                    "CANCEL-ACTION-process-update");
            }
            else if (hadActiveUseTarget || hadActiveWeaponTarget || hadActionMirroredMovement)
            {
                ClearUseTargetAndReleaseControl(
                    conn,
                    "CANCEL-ACTION-process-update",
                    input.ComponentId,
                    sendClientControlReset: false,
                    preserveActiveWeaponChild: true);
            }
            Debug.LogError($"[PLAYER-ACTION-APPLY] action=Cancel conn={input.ConnId} component={input.ComponentId} session={input.SessionId} receivedTick={input.ReceivedTick} packetWriterTick={input.PacketWriterTick} simulationApplyTick={simulationTick} messageIndex={input.MessageIndex} pendingUseTargetCleared={hadPendingUseTarget} pendingUsePositionCleared={pendingUsePositionCleared} pendingSpellCleared={pendingSpellCleared} pendingTarget={pendingTargetId} activeUseTarget={hadActiveUseTarget} activeUsePositionStopped={stoppedUsePosition} actionMirroredMovement={hadActionMirroredMovement} activeWeaponTarget={hadActiveWeaponTarget} activeWeaponChild={activeWeaponChild} sourceFunction=ClientEntityManager::update@0x005D9E30->ClientEntityManager::processMessage@0x005DA460->UnitBehavior::processUpdate@0x00520020->Behavior::processUpdate@0x00515620 opcode=0x03 slot=Behavior+0x78");
        }
    }
}
