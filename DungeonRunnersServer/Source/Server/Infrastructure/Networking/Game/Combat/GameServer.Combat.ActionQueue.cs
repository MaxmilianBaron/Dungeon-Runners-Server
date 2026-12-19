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
    private bool QueuePlayerUseTargetActionResponse(RRConnection conn, PendingPlayerUseTargetActionInput input, Combat.Monster monster, RRConnection targetPlayer)
    {
        if (conn == null
            || input.ComponentId == 0
            || !IsAvatarOrAvatarComponentId(conn, input.ComponentId))
            return false;
        bool queuesPendingBehaviorAction = input.GnomeEntityId != 0
            ? HasCurrentPlayerBehaviorSlot(conn)
            : targetPlayer != null
            ? ShouldQueuePendingUseTargetBehaviorAction(conn, input.UseFlags, targetPlayer)
            : ShouldQueuePendingUseTargetBehaviorAction(conn, input.UseFlags, monster);
        bool isSkillAction = input.UseFlags >= 100;
        EntitySynchInfoContext actionResponseContext = isSkillAction
            ? EntitySynchInfoContext.PlayerActionResponse
            : EntitySynchInfoContext.PlayerBasicAttackResponse;
        string actionResponseEntitySynchInfoTag = isSkillAction
            ? "PlayerActionResponse"
            : "PlayerBasicAttackResponse";
        if (!SendUseTargetActionResponse(
            conn,
            input.ComponentId,
            input.ResponseId,
            input.ManipulatorId,
            input.UseFlags,
            input.TargetId,
            actionResponseContext,
            actionResponseEntitySynchInfoTag,
            "scheduled-useTarget",
            input.InstanceKey))
            return false;

        if (queuesPendingBehaviorAction)
        {
            bool peerPendingRelayed = RelayPendingUseTargetActionToPeers(conn, input.ManipulatorId, input.UseFlags, input.TargetId, "MP-SWING-PENDING");
            Debug.LogError($"[MP-SWING-DEFER] src={conn.LoginName} target={input.TargetId} component={input.ComponentId} manip={input.ManipulatorId} flags={input.UseFlags} tick={_combatTick} peerPendingRelayed={peerPendingRelayed} sourceFunction=Behavior::processUpdate@0x00515620 opcode=0x01->Behavior::doActionLocal@0x00515130 slot=Behavior+0x78");
            return true;
        }

        RelayUseTargetActionToPeers(conn, input.ResponseId, input.ManipulatorId, input.UseFlags, input.TargetId, "MP-SWING");
        return true;
    }

    private long ReservePlayerUseTargetAction(RRConnection conn)
    {
        if (conn == null)
            return 0;
        long admissionSequence = ++_nextPlayerUseTargetAdmissionSequence;
        conn.LastPlayerUseTargetActionSequence = admissionSequence;
        return admissionSequence;
    }

    private bool IsActivePlayerUseTargetInput(PendingPlayerUseTargetActionInput input, RRConnection conn)
    {
        return conn != null
            && conn.HasActiveUseTarget
            && conn.ActiveUseTargetId == input.TargetId
            && conn.ActiveUseTargetPlayerConnId == input.TargetPlayerConnId
            && conn.ActiveUseTargetComponentId == input.ComponentId
            && conn.ActiveUseTargetFlags == input.UseFlags
            && conn.ActiveUseTargetSessionId == input.ManipulatorId;
    }

    private bool IsActivePlayerUseTargetBusyForInput(PendingPlayerUseTargetActionInput input, RRConnection conn, Combat.Monster monster)
    {
        return IsActivePlayerUseTargetInput(input, conn)
            && input.TargetPlayerConnId == 0
            && monster != null
            && Combat.WeaponUseRuntime.Instance.IsWeaponBusyOnKilledTarget(conn, monster);
    }

    private bool UsesNativeMonsterTargetRejection(RRConnection conn, byte useFlags)
    {
        return IsBasicWeaponManipulatorId(useFlags)
            || (useFlags >= 100 && Combat.SpellDatabase.TryValidatePlayerPveTargetRuntime(ResolveSpellFromManip(conn, useFlags), out _));
    }

    private void RejectUnavailablePlayerUseTargetAction(
        RRConnection conn,
        PendingPlayerUseTargetActionInput input,
        Combat.Monster monster,
        uint simulationTick,
        string reason,
        bool failureAlreadyQueued = false)
    {
        if (conn == null)
            return;
        if (input.TargetPlayerConnId == 0 && input.GnomeEntityId == 0 && UsesNativeMonsterTargetRejection(conn, input.UseFlags))
        {
            bool isSkill = input.UseFlags >= 100;
            bool actionResponseQueued = input.PacketSent
                || (conn.IsConnected && SendUseTargetActionResponse(
                    conn,
                    input.ComponentId,
                    input.ResponseId,
                    input.ManipulatorId,
                    input.UseFlags,
                    input.TargetId,
                    isSkill ? EntitySynchInfoContext.PlayerActionResponse : EntitySynchInfoContext.PlayerBasicAttackResponse,
                    isSkill ? "PlayerActionResponse" : "PlayerBasicAttackResponse",
                    reason,
                    input.InstanceKey));
            Debug.LogError($"[PLAYER-ACTION-REJECT] action=UseTarget conn={conn.ConnId} component={input.ComponentId} responseId={input.ResponseId} manip={input.ManipulatorId} target={input.TargetId} monster={input.MonsterEntityId} admissionSequence={input.AdmissionSequence} responseQueued={actionResponseQueued} packetSent={input.PacketSent} reason={reason} sourceFunction=Behavior::doActionLocal@0x00515130->UseTarget::validate@0x00547EE0->ClientUnitBehavior::OnDoActionFailed@0x00518D40");
            return;
        }
        bool actionFailureQueued = failureAlreadyQueued
            || input.PacketSent
            || (conn.IsConnected && SendUseTargetActionFailure(conn, input.ComponentId, input.ResponseId, reason, instanceKey: input.InstanceKey));
        if (input.AdmissionSequence > 0 && conn.LastPlayerUseTargetActionSequence != input.AdmissionSequence)
            return;
        Combat.Monster activeWeaponTarget = conn.HasActiveUseTarget
            && conn.ActiveUseTargetPlayerConnId == 0
            && IsBasicWeaponManipulatorId(conn.ActiveUseTargetFlags)
            ? Combat.CombatRuntime.Instance.GetMonster(conn.ActiveUseTargetId)
                ?? Combat.CombatRuntime.Instance.GetMonsterByComponent(conn.ActiveUseTargetId)
            : null;
        if (IsActivePlayerUseTargetBusyForInput(input, conn, monster)
            || Combat.WeaponUseRuntime.Instance.IsWeaponBusyOnKilledTarget(conn, activeWeaponTarget))
        {
            DiscardPendingUseTargetBehaviorAction(conn, "UseTarget-unavailable-preserve-busy-active");
            Debug.LogError($"[PLAYER-ACTION-FAILURE] action=UseTarget conn={conn.ConnId} target={input.TargetId} monster={input.MonsterEntityId} admissionSequence={input.AdmissionSequence} failureQueued={actionFailureQueued} reason=active-weapon-busy-preserved");
            return;
        }

        byte activeSessionId = conn.ActiveUseTargetSessionId;
        bool hadActiveUseTarget = conn.HasActiveUseTarget;
        DiscardPendingUseTargetBehaviorAction(conn, $"UseTarget-{reason}");
        ClearUseTargetAndReleaseControl(conn, $"ATTACK-{reason}", input.ComponentId, true, hadActiveUseTarget);
        if (hadActiveUseTarget)
        {
            MarkPeerUseTargetTerminated(conn, activeSessionId, simulationTick);
            conn.PlayerBehaviorActionStoppedTick = simulationTick;
        }
        else
        {
            ArmPeerUseTargetTermination(conn, input.ManipulatorId, unchecked(simulationTick + 1));
        }
        Debug.LogError($"[PLAYER-ACTION-REJECT] action=UseTarget conn={conn.ConnId} component={input.ComponentId} responseId={input.ResponseId} manip={input.ManipulatorId} target={input.TargetId} monster={input.MonsterEntityId} admissionSequence={input.AdmissionSequence} failureQueued={actionFailureQueued} hadActiveUseTarget={hadActiveUseTarget} reason={reason}");
    }

    private bool QueuePendingPlayerUseTargetActionInput(RRConnection conn, ushort componentId, byte responseId,
        byte manipulatorId, byte useFlags, ushort targetId, Combat.Monster monster, long admissionSequence = 0)
    {
        if (conn == null || monster == null || componentId == 0 || monster.EntityId == 0)
            return false;
        if (admissionSequence <= 0)
            admissionSequence = ReservePlayerUseTargetAction(conn);

        _pendingPlayerUseTargetActionInputs.Add(new PendingPlayerUseTargetActionInput
        {
            ConnId = conn.ConnId,
            InstanceKey = RoomRuntime.NormalizeInstanceKey(ResolveConnectionInstanceKey(conn)),
            ComponentId = componentId,
            ResponseId = responseId,
            ManipulatorId = manipulatorId,
            UseFlags = useFlags,
            TargetId = targetId,
            MonsterEntityId = monster.EntityId,
            ReceivedTick = _combatTick,
            AdmissionSequence = admissionSequence
        });
        Debug.LogError($"[PLAYER-ACTION-QUEUE] action=UseTarget conn={conn.ConnId} component={componentId} responseId={responseId} manip={manipulatorId} flags={useFlags} target={targetId} monster={monster.EntityId} admissionSequence={admissionSequence} receivedTick={_combatTick} phase=await-client-entity-writer");
        return true;
    }

    private void QueueUnresolvedPlayerUseTargetActionInput(RRConnection conn, ushort componentId, byte responseId,
        byte manipulatorId, byte useFlags, ushort targetId, string rejectionReason, long admissionSequence = 0)
    {
        if (!IsAvatarOrAvatarComponentId(conn, componentId))
            return;
        _pendingPlayerUseTargetActionInputs.Add(new PendingPlayerUseTargetActionInput
        {
            ConnId = conn.ConnId,
            InstanceKey = RoomRuntime.NormalizeInstanceKey(ResolveConnectionInstanceKey(conn)),
            ComponentId = componentId,
            ResponseId = responseId,
            ManipulatorId = manipulatorId,
            UseFlags = useFlags,
            TargetId = targetId,
            RejectionReason = rejectionReason,
            ReceivedTick = _combatTick,
            AdmissionSequence = admissionSequence > 0 ? admissionSequence : ReservePlayerUseTargetAction(conn)
        });
    }

    private bool QueuePendingPlayerUseTargetActionInput(RRConnection conn, ushort componentId, byte responseId,
        byte manipulatorId, byte useFlags, ushort targetId, RRConnection targetPlayer, long admissionSequence = 0)
    {
        if (conn == null || targetPlayer == null || componentId == 0 || targetPlayer.ConnId == 0)
            return false;
        if (admissionSequence <= 0)
            admissionSequence = ReservePlayerUseTargetAction(conn);

        _pendingPlayerUseTargetActionInputs.Add(new PendingPlayerUseTargetActionInput
        {
            ConnId = conn.ConnId,
            InstanceKey = RoomRuntime.NormalizeInstanceKey(ResolveConnectionInstanceKey(conn)),
            ComponentId = componentId,
            ResponseId = responseId,
            ManipulatorId = manipulatorId,
            UseFlags = useFlags,
            TargetId = targetId,
            TargetPlayerConnId = targetPlayer.ConnId,
            ReceivedTick = _combatTick,
            AdmissionSequence = admissionSequence
        });
        Debug.LogError($"[PLAYER-ACTION-QUEUE] action=UseTargetPvp conn={conn.ConnId} component={componentId} responseId={responseId} manip={manipulatorId} flags={useFlags} target={targetId} targetConn={targetPlayer.ConnId} admissionSequence={admissionSequence} receivedTick={_combatTick} phase=await-client-entity-writer");
        return true;
    }

    private void QueuePendingPlayerUsePositionWeaponActionInput(
        RRConnection conn,
        ushort componentId,
        byte responseId,
        byte sessionId,
        byte manipulatorId,
        int targetFixedX,
        int targetFixedY,
        int targetFixedZ)
    {
        if (conn == null || componentId == 0 || !IsBasicWeaponManipulatorId(manipulatorId))
            return;
        _pendingPlayerUsePositionWeaponActionInputs.Add(new PendingPlayerUsePositionWeaponActionInput
        {
            ConnId = conn.ConnId,
            InstanceKey = RoomRuntime.NormalizeInstanceKey(ResolveConnectionInstanceKey(conn)),
            ComponentId = componentId,
            ResponseId = responseId,
            SessionId = sessionId,
            ManipulatorId = manipulatorId,
            TargetFixedX = targetFixedX,
            TargetFixedY = targetFixedY,
            TargetFixedZ = targetFixedZ,
            ReceivedTick = _combatTick
        });
        Debug.LogError($"[PLAYER-ACTION-QUEUE] action=UsePositionWeapon conn={conn.ConnId} component={componentId} responseId={responseId} session={sessionId} manipulator={manipulatorId} targetFixed=({targetFixedX},{targetFixedY},{targetFixedZ}) receivedTick={_combatTick} phase=await-client-entity-writer sourceFunction=UsePosition::processUpdate@0x00546BB0");
    }

    private int DiscardPendingPlayerUsePositionWeaponBehaviorAction(RRConnection conn, string source)
    {
        if (conn == null)
            return 0;
        int removed = _pendingPlayerUsePositionBehaviorActions.RemoveAll(action =>
            action.ConnId == conn.ConnId && action.WeaponAction);
        if (removed > 0)
            Debug.LogError($"[PLAYER-ACTION-PENDING-CLEAR] action=UsePositionWeapon conn={conn.ConnId} removed={removed} source={source ?? "unknown"} slot=Behavior+0x78");
        return removed;
    }

    private int DiscardPendingPlayerSpellBehaviorAction(RRConnection conn, long preserveSequence, string source)
    {
        if (conn == null)
            return 0;
        int removed = _pendingPlayerUsePositionBehaviorActions.RemoveAll(action =>
            action.ConnId == conn.ConnId
            && !action.WeaponAction
            && (preserveSequence == 0 || action.SourceSequence != preserveSequence));
        if (removed > 0)
            Debug.LogError($"[PLAYER-ACTION-PENDING-CLEAR] action=UsePositionSpell conn={conn.ConnId} removed={removed} preserveSequence={preserveSequence} source={source ?? "unknown"} reason=4 slot=Behavior+0x78 sourceFunction=Behavior::doActionLocal@0x00515130->Action::onActionRemoved@vtable+0xAC");
        return removed;
    }

    private static bool IsBehaviorOccupied(RRConnection conn) =>
        conn.AvatarSpawnUpdatesRemaining != 0 || conn.Knockback.BlocksActions
        || conn.HasActiveUseTarget || conn.UsePositionActionMirrored;

    private bool HasCurrentPlayerBehaviorSlot(RRConnection conn) =>
        conn != null && (IsBehaviorOccupied(conn) || HasActiveSkillBehaviorSlot(conn));

    private bool HasCurrentPositionBehaviorSlot(RRConnection conn, PendingPlayerUsePositionBehaviorAction action)
    {
        if (action.WeaponAction)
            return HasCurrentPlayerBehaviorSlot(conn);

        // A position cast can already hold its own reservation when promoted.
        return IsBehaviorOccupied(conn)
            || HasActiveSkillBehaviorSlot(conn, GetActiveSkillBusyKey(conn, action.ComponentId, action.ManipulatorId));
    }

    private uint ResolveUsePositionBehaviorBusyUntilTick(
        RRConnection conn,
        PendingPlayerUsePositionBehaviorAction action,
        uint simulationTick)
    {
        if (action.WeaponAction)
        {
            uint playerEntityId = conn?.Avatar != null && conn.Avatar.Id > 0
                ? (uint)conn.Avatar.Id
                : 0u;
            return playerEntityId != 0
                && Combat.WeaponUseRuntime.Instance.TryGetUsePositionNaturalTerminationTick(playerEntityId, out uint terminationTick)
                    ? terminationTick
                    : simulationTick;
        }
        return TryGetActiveSkillBusyUntilTick(conn, action.ComponentId, action.ManipulatorId, out uint busyUntilTick)
            ? busyUntilTick
            : simulationTick;
    }

    private void StartPlayerUsePositionBehaviorAction(
        RRConnection conn,
        PendingPlayerUsePositionBehaviorAction action,
        uint simulationTick,
        bool promoted = false)
    {
        if (!action.WeaponAction && !StartPositionSpell(action.SpellInput, simulationTick, promoted))
            return;
        uint busyUntilTick = ResolveUsePositionBehaviorBusyUntilTick(conn, action, simulationTick);
        conn.UsePositionActionMirrored = true;
        conn.UsePositionActionStoppedFollowClient = false;
        conn.UsePositionActionComponentId = action.ComponentId;
        conn.UsePositionManipulatorId = action.ManipulatorId;
        conn.UsePositionActionSessionId = action.SessionId;
        conn.UsePositionSpellSequence = action.WeaponAction ? 0 : action.SourceSequence;
        conn.UsePositionActionTargetFixedX = action.TargetFixedX;
        conn.UsePositionActionTargetFixedY = action.TargetFixedY;
        conn.UsePositionActionTargetFixedZ = action.TargetFixedZ;
        conn.UsePositionActionApplyTick = simulationTick;
        conn.UsePositionActionBusyUntilTick = action.WeaponAction ? uint.MaxValue : busyUntilTick;
        conn.UsePositionWeaponAction = action.WeaponAction;
        conn.UsePositionActionAdmissionFollowClientRecords = Math.Max(0, action.FollowClientRecordsAtAdmission);
        if (!action.WeaponAction)
            ArmPeerUsePositionTermination(conn, action.SessionId, busyUntilTick > 0 ? busyUntilTick - 1 : simulationTick);
        Debug.LogError($"[PLAYER-ACTION-APPLY] action=UsePosition conn={conn.ConnId} component={action.ComponentId} session={action.SessionId} manipulator={action.ManipulatorId} weapon={action.WeaponAction} receivedTick={action.ReceivedTick} packetWriterTick={action.PacketWriterTick} simulationApplyTick={simulationTick} messageIndex={action.WireMessageIndex} followClientRecords={conn.UsePositionActionAdmissionFollowClientRecords} busyUntilTick={conn.UsePositionActionBusyUntilTick} targetFixed=({action.TargetFixedX},{action.TargetFixedY},{action.TargetFixedZ}) sourceFunction=ClientEntityManager::update@0x005D9E30->Behavior::doActionLocal@0x00515130->UsePosition::start@0x00546F80");
    }

    private void AdmitPlayerUsePositionBehaviorAction(
        RRConnection conn,
        PendingPlayerUsePositionBehaviorAction action,
        uint simulationTick)
    {
        DiscardPendingUseTargetBehaviorAction(conn, "UsePosition-replaces-pending-UseTarget");
        DiscardPendingSelfCastBehaviorAction(conn);
        int replaced = _pendingPlayerUsePositionBehaviorActions.RemoveAll(pending => pending.ConnId == conn.ConnId);
        if (HasCurrentPositionBehaviorSlot(conn, action))
        {
            if (action.WeaponAction && conn.UsePositionWeaponAction)
            {
                StopPlayerUsePositionAction(
                    conn,
                    simulationTick,
                    false,
                    "Behavior::doInterruptLocal@0x00515290->UsePosition::terminate@0x00515CC0");
                StartPlayerUsePositionBehaviorAction(conn, action, simulationTick);
                return;
            }
            _pendingPlayerUsePositionBehaviorActions.Add(action);
            Debug.LogError($"[PLAYER-ACTION-PENDING] action=UsePosition conn={conn.ConnId} session={action.SessionId} manipulator={action.ManipulatorId} weapon={action.WeaponAction} replaced={replaced} packetWriterTick={action.PacketWriterTick} simulationApplyTick={simulationTick} messageIndex={action.WireMessageIndex} sourceFunction=Behavior::doActionLocal@0x00515130 slot=Behavior+0x78");
            return;
        }
        StartPlayerUsePositionBehaviorAction(conn, action, simulationTick);
    }

    private void PromotePendingPlayerUsePositionBehaviorActions(uint simulationTick)
    {
        for (int actionIndex = 0; actionIndex < _pendingPlayerUsePositionBehaviorActions.Count;)
        {
            PendingPlayerUsePositionBehaviorAction action = _pendingPlayerUsePositionBehaviorActions[actionIndex];
            if (!_connections.TryGetValue(action.ConnId, out RRConnection conn)
                || conn == null
                || !conn.IsConnected
                || !conn.IsSpawned
                || !IsPendingConnectionInstanceCurrent(conn, action.InstanceKey)
                // Test while recovery still holds the slot. Once it ends, the old
                // generation would be admitted as a fresh cast.
                || (!action.WeaponAction && !conn.Knockback.AcceptsPendingAction(action.SpellInput.ActionResponseId)))
            {
                _pendingPlayerUsePositionBehaviorActions.RemoveAt(actionIndex);
                continue;
            }
            if (HasCurrentPositionBehaviorSlot(conn, action))
            {
                actionIndex++;
                continue;
            }
            _pendingPlayerUsePositionBehaviorActions.RemoveAt(actionIndex);
            if (action.WeaponAction
                && !TryRegisterPendingPlayerUsePositionWeaponAction(conn, action, simulationTick))
                continue;
            StartPlayerUsePositionBehaviorAction(conn, action, simulationTick, promoted: true);
        }
    }

    private bool TryRegisterPendingPlayerUsePositionWeaponAction(
        RRConnection conn,
        PendingPlayerUsePositionBehaviorAction action,
        uint simulationTick)
    {
        if (conn == null || conn.Avatar == null || conn.Avatar.Id <= 0)
            return false;
        PlayerState state = GetPlayerState(conn.ConnId.ToString());
        if (state == null)
            return false;
        bool used = Combat.WeaponUseRuntime.Instance.RegisterUsePosition(
            conn.ConnId.ToString(),
            state,
            conn,
            action.ComponentId,
            action.SessionId,
            action.ManipulatorId,
            action.TargetFixedX,
            action.TargetFixedY,
            action.TargetFixedZ,
            simulationTick);
        if (!used)
        {
            Debug.LogError($"[PLAYER-ACTION-APPLY-SKIP] action=UsePositionWeapon conn={conn.ConnId} session={action.SessionId} manipulator={action.ManipulatorId} simulationApplyTick={simulationTick} reason=manipulator-use-failed sourceFunction=UsePosition::CheckInitUse@0x00547850->UsePosition::validateManipulator@0x00547760->MeleeWeapon::use@0x00591810");
            return false;
        }
        ClearZoneSpawnInvulnerability(conn, $"ACTION-0x51 manipulator={action.ManipulatorId}");
        return true;
    }

    private void BeginPendingUseTarget(RRConnection conn, ushort componentId, byte responseId,
        byte sessionId, byte flags, ushort targetId)
    {
        ClearPendingUseTargetBehaviorAction(conn);
        conn.HasPendingUseTargetAction = true;
        conn.PendingUseTargetActionId = targetId;
        conn.PendingUseTargetFlags = flags;
        conn.PendingUseTargetComponentId = componentId;
        conn.PendingUseTargetSessionId = sessionId;
        conn.PendingUseTargetResponseId = responseId;
        conn.PendingUseTargetReceivedTick = _combatTick;
        conn.PendingUseTargetActionSequence = conn.LastPlayerUseTargetActionSequence;
    }

    private static void ClearPendingUseTargetBehaviorAction(RRConnection conn)
    {
        if (conn == null)
            return;
        conn.HasPendingUseTargetAction = false;
        conn.PendingUseTargetActionId = 0;
        conn.PendingUseTargetMonsterEntityId = 0;
        conn.PendingUseTargetPlayerConnId = 0;
        conn.PendingUseTargetFlags = 0;
        conn.PendingUseTargetComponentId = 0;
        conn.PendingUseTargetSessionId = 0;
        conn.PendingUseTargetResponseId = 0;
        conn.PendingUseTargetReceivedTick = 0;
        conn.PendingUseTargetActionSequence = 0;
        conn.PendingUseTargetIsActivation = false;
        conn.PendingUseTargetIsRedundant = false;
    }

    private bool DiscardPendingUseTargetBehaviorAction(RRConnection conn, string source)
    {
        if (conn == null || !conn.HasPendingUseTargetAction)
            return false;
        ushort targetId = conn.PendingUseTargetActionId;
        uint monsterEntityId = conn.PendingUseTargetMonsterEntityId;
        byte sessionId = conn.PendingUseTargetSessionId;
        ClearPendingUseTargetBehaviorAction(conn);
        Debug.LogError($"[PLAYER-ACTION-PENDING-CLEAR] action=UseTarget conn={conn.ConnId} target={targetId} monster={monsterEntityId} session={sessionId} source={source ?? "unknown"} reason=4 slot=Behavior+0x78 sourceFunction=Behavior::doActionLocal@0x00515130->Action::onActionRemoved@vtable+0xAC");
        return true;
    }

    private static bool IsUseTargetActionRedundant(byte currentManipulatorId, ushort currentTargetId,
        byte incomingManipulatorId, ushort incomingTargetId)
    {
        bool currentWeapon = currentManipulatorId == 10 || currentManipulatorId == 11;
        bool incomingWeapon = incomingManipulatorId == 10 || incomingManipulatorId == 11;
        bool manipulatorEquivalent = (currentWeapon && incomingWeapon) || currentManipulatorId == incomingManipulatorId;
        return manipulatorEquivalent && currentTargetId == incomingTargetId;
    }

    private bool PreparePendingUseTarget(RRConnection conn, byte responseId)
    {
        // Behavior::processUpdate checks the generation before replacing the pending action.
        if (!conn.Knockback.AcceptsPendingAction(responseId))
            return false;
        DiscardPendingPlayerUsePositionWeaponBehaviorAction(conn, "UseTarget-replaces-pending-UsePosition");
        DiscardPendingPlayerSpellBehaviorAction(conn, 0, "UseTarget-replaces-pending-UsePosition");
        DiscardPendingSelfCastBehaviorAction(conn);
        return true;
    }

    private void QueuePendingUseTargetBehaviorAction(RRConnection conn, ushort componentId, byte responseId,
        byte manipulatorId, byte useFlags, ushort targetId, Combat.Monster monster)
    {
        if (conn == null || monster == null || !PreparePendingUseTarget(conn, responseId))
            return;
        bool replaced = conn.HasPendingUseTargetAction;
        ushort replacedTarget = conn.PendingUseTargetActionId;
        bool isRedundant = conn.HasActiveUseTarget
            && IsUseTargetActionRedundant(conn.ActiveUseTargetFlags, conn.ActiveUseTargetId, useFlags, targetId);
        BeginPendingUseTarget(conn, componentId, responseId, manipulatorId, useFlags, targetId);
        conn.PendingUseTargetMonsterEntityId = monster.EntityId;
        conn.PendingUseTargetIsRedundant = isRedundant;
        Debug.LogError($"[PLAYER-ACTION-PENDING] action=UseTarget conn={conn.ConnId} current={conn.ActiveUseTargetId} currentManipulator={conn.ActiveUseTargetFlags} target={targetId} incomingManipulator={useFlags} redundant={isRedundant} monster={monster.EntityId} replaced={replaced} replacedTarget={replacedTarget} tick={_combatTick} sourceFunction=Behavior::doActionLocal@0x00515130->UseTarget::IsRedundant@0x005482E0 slot=Behavior+0x78");
    }

    private void QueuePendingUseTargetBehaviorAction(RRConnection conn, ushort componentId, byte responseId,
        byte manipulatorId, byte useFlags, ushort targetId, RRConnection targetPlayer)
    {
        if (conn == null || targetPlayer == null || !PreparePendingUseTarget(conn, responseId))
            return;
        bool replaced = conn.HasPendingUseTargetAction;
        ushort replacedTarget = conn.PendingUseTargetActionId;
        bool isRedundant = conn.HasActiveUseTarget
            && conn.ActiveUseTargetPlayerConnId == targetPlayer.ConnId
            && IsUseTargetActionRedundant(conn.ActiveUseTargetFlags, conn.ActiveUseTargetId, useFlags, targetId);
        BeginPendingUseTarget(conn, componentId, responseId, manipulatorId, useFlags, targetId);
        conn.PendingUseTargetPlayerConnId = targetPlayer.ConnId;
        conn.PendingUseTargetIsRedundant = isRedundant;
        Debug.LogError($"[PLAYER-ACTION-PENDING] action=UseTargetPvp conn={conn.ConnId} current={conn.ActiveUseTargetId} currentManipulator={conn.ActiveUseTargetFlags} target={targetId} targetConn={targetPlayer.ConnId} incomingManipulator={useFlags} redundant={isRedundant} replaced={replaced} replacedTarget={replacedTarget} tick={_combatTick}");
    }

    private bool ShouldQueuePendingUseTargetBehaviorAction(RRConnection conn, byte useFlags, Combat.Monster monster)
    {
        return conn != null
            && monster != null
            && monster.IsAlive
            && HasCurrentPlayerBehaviorSlot(conn);
    }

    private bool ShouldQueuePendingUseTargetBehaviorAction(RRConnection conn, byte useFlags, RRConnection targetPlayer)
    {
        return conn != null
            && targetPlayer != null
            && targetPlayer.IsConnected
            && targetPlayer.IsSpawned
            && HasCurrentPlayerBehaviorSlot(conn);
    }

    private void PromotePendingPlayerUseTargetBehaviorAction(uint playerEntityId, uint simulationTick)
    {
        RRConnection conn = FindConnectionByAvatarEntityId(playerEntityId);
        if (conn == null || !conn.HasPendingUseTargetAction)
            return;
        if (conn.PlayerBehaviorActionStoppedTick == simulationTick)
            return;
        if (HasCurrentPlayerBehaviorSlot(conn))
            return;
        ushort targetId = conn.PendingUseTargetActionId;
        uint monsterEntityId = conn.PendingUseTargetMonsterEntityId;
        int targetPlayerConnId = conn.PendingUseTargetPlayerConnId;
        byte useFlags = conn.PendingUseTargetFlags;
        ushort componentId = conn.PendingUseTargetComponentId;
        byte sessionId = conn.PendingUseTargetSessionId;
        byte responseId = conn.PendingUseTargetResponseId;
        uint receivedTick = conn.PendingUseTargetReceivedTick;
        long admissionSequence = conn.PendingUseTargetActionSequence;
        bool activateCompanion = conn.PendingUseTargetIsActivation;
        ClearPendingUseTargetBehaviorAction(conn);
        if (activateCompanion)
        {
            if (BlingGnomeRuntime.Instance.TryResolveGnomeTargetPositionFixed(conn, targetId, out int x, out int y, out _)
                && StartActivateMoving(conn, targetId, x, y, ACTIVATE_UNIT_TARGET_RADIUS_FIXED, movingEntityId: targetId))
                AdmitPlayerActivateAction(conn, simulationTick, 0, conn.UnitFollowClientReceivedOrdinal);
            return;
        }
        Combat.Monster monster = CombatRuntime.Instance.GetMonster(monsterEntityId);
        RRConnection targetPlayer = targetPlayerConnId != 0 && _connections.TryGetValue(targetPlayerConnId, out RRConnection resolvedTargetPlayer)
            ? resolvedTargetPlayer
            : null;
        bool monsterAvailable = monster != null && monster.IsAlive && CombatRuntime.Instance.PeekMonsterCurrentHPWire(monster) != 0;
        bool playerAvailable = targetPlayer != null && IsPvpActionTargetAvailable(conn, targetPlayer, useFlags);
        bool gnomeAvailable = monsterEntityId == 0 && targetPlayerConnId == 0 && IsBlingGnomeSkillTargetAvailable(conn, useFlags, targetId);
        if (!monsterAvailable && !playerAvailable && !gnomeAvailable)
        {
            bool nativeMonsterRejection = monsterEntityId != 0 && UsesNativeMonsterTargetRejection(conn, useFlags);
            bool sent = !nativeMonsterRejection
                && conn.IsConnected
                && SendUseTargetActionFailure(conn, componentId, responseId, "pending-target-unavailable", admissionSequence);
            ArmPeerUseTargetTermination(conn, sessionId, unchecked(simulationTick + 1));
            if (nativeMonsterRejection && monster != null)
            {
                ActivateUseTarget(conn, targetId, useFlags, componentId, sessionId, responseId: responseId);
                conn.ActiveUseTargetActionSequence = admissionSequence;
                conn.ActiveUseTargetTerminal = true;
                Debug.LogError($"[PLAYER-ACTION-PROMOTE] action=UseTarget conn={conn.ConnId} target={targetId} monster={monsterEntityId} receivedTick={receivedTick} tick={simulationTick} state=4 sourceFunction=Behavior::update@0x005154B0->UseTarget::States@0x00548370");
                return;
            }
            ushort controlComponentId = ResolveClientControlComponentId(conn, componentId);
            bool controlResetQueued = !nativeMonsterRejection
                && conn.IsConnected
                && conn.IsSpawned
                && controlComponentId != 0
                && !HasCurrentPlayerBehaviorAction(conn, playerEntityId);
            if (controlResetQueued)
                SendClientControlReset(conn, controlComponentId);
            Debug.LogError($"[PLAYER-ACTION-PROMOTE-SKIP] action=UseTarget conn={conn.ConnId} target={targetId} monster={monsterEntityId} targetConn={targetPlayerConnId} receivedTick={receivedTick} admissionSequence={admissionSequence} tick={simulationTick} actionFailureSent={sent} controlResetQueued={controlResetQueued} controlComponent={controlComponentId} reason=target-unavailable sourceFunction=Behavior::update@0x005154B0->UnitBehavior::onActionStopped@0x005205E0->UnitBehavior::RemarryClientToLogicalMovement@0x00520890");
            return;
        }
        if (gnomeAvailable)
            HandlePlayerUseBlingGnome(conn, componentId, responseId, sessionId, useFlags, targetId, behaviorChildStart: true);
        else if (targetPlayer != null)
            HandlePlayerAttackPlayer(conn, componentId, responseId, sessionId, useFlags, targetId, targetPlayer, behaviorChildStart: true);
        else
            HandlePlayerAttackMonster(conn, componentId, responseId, sessionId, useFlags, targetId, monster, behaviorChildStart: true);
        bool startedCurrentUseTarget = conn.HasActiveUseTarget
            && conn.ActiveUseTargetId == targetId
            && conn.ActiveUseTargetPlayerConnId == targetPlayerConnId
            && conn.ActiveUseTargetComponentId == componentId
            && conn.ActiveUseTargetFlags == useFlags
            && conn.ActiveUseTargetSessionId == sessionId;
        if (startedCurrentUseTarget)
        {
            conn.ActiveUseTargetActionSequence = admissionSequence;
            ProcessPlayerUseTargetStart(conn, simulationTick);
        }
        Debug.LogError($"[PLAYER-ACTION-PROMOTE] action=UseTarget conn={conn.ConnId} target={targetId} monster={monsterEntityId} targetConn={targetPlayerConnId} receivedTick={receivedTick} tick={simulationTick} startedCurrent={startedCurrentUseTarget} peerAdmission=pending-response sourceFunction=Behavior::update@0x005154B0 slot=Behavior+0x78->Behavior+0x70");
    }

    private void ProcessPlayerUseTargetStart(RRConnection conn, uint simulationTick)
    {
        if (conn == null
            || !conn.HasActiveUseTarget
            || conn.ActiveUseTargetFlags >= 100
            || !conn.UseTargetMovingActive
            || !conn.UseTargetMovingActionMirrored
            || !conn.UseTargetMovingInputAdmitted
            || unchecked((int)(simulationTick - conn.UseTargetMovingAdmissionTick)) < 0)
            return;
        PlayerState state = GetPlayerState(conn.ConnId.ToString());
        if (state == null
            || !TryResolveUseTargetMovingTargetFixedReadOnly(conn, out int targetFixedX, out int targetFixedY, out _))
            return;
        int actorFixedX = conn.HasLivePlayerPosition ? conn.LivePlayerPosFixedX : conn.PlayerPosFixedX;
        int actorFixedY = conn.HasLivePlayerPosition ? conn.LivePlayerPosFixedY : conn.PlayerPosFixedY;
        int actorFixedZ = conn.HasLivePlayerPosition ? conn.LivePlayerPosFixedZ : conn.PlayerPosFixedZ;
        if (conn.UseTargetMovingHasFixedState)
        {
            actorFixedX = conn.UseTargetMovingFixedX;
            actorFixedY = conn.UseTargetMovingFixedY;
            actorFixedZ = conn.UseTargetMovingFixedZ;
        }
        if (TryCompleteActionMirroredUseTargetMovingForUse(
            conn,
            state,
            simulationTick,
            targetFixedX,
            targetFixedY,
            actorFixedX,
            actorFixedY,
            actorFixedZ))
            return;
        BeginActionMirroredUseTargetMoving(conn, simulationTick, targetFixedX, targetFixedY);
    }
}
