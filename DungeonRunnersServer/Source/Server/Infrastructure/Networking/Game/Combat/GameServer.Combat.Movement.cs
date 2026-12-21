using System;
using System.Buffers.Binary;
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
        private static void ResolveAuthoritativePlayerPositionFixed(RRConnection conn, out int fixedX, out int fixedY, out int fixedZ)
        {
            CombatPlayer player = conn?.Avatar != null && conn.Avatar.Id > 0
                ? CombatRuntime.Instance.GetPlayer((uint)conn.Avatar.Id)
                : null;
            if (player != null)
            {
                fixedX = player.ClientSimulationPosFixedX;
                fixedY = player.ClientSimulationPosFixedY;
                fixedZ = player.ClientSimulationPosFixedZ;
                return;
            }
            fixedX = conn != null && conn.HasReflectedAvatarPosition ? conn.ReflectedAvatarPosFixedX : conn?.PlayerPosFixedX ?? 0;
            fixedY = conn != null && conn.HasReflectedAvatarPosition ? conn.ReflectedAvatarPosFixedY : conn?.PlayerPosFixedY ?? 0;
            fixedZ = conn != null && conn.HasReflectedAvatarPosition ? conn.ReflectedAvatarPosFixedZ : conn?.PlayerPosFixedZ ?? 0;
        }

        private void DrainAvatarAggroSamples()
        {
            foreach (var conn in GetConnectionInsertionOrderSnapshot())
            {
                uint avatarId = conn.SpawnedAvatarId;
                if (avatarId == 0)
                {
                    // Movement belongs to this spawn and must not reach a later avatar.
                    conn.AvatarAggroSampleQueue.Clear();
                    continue;
                }
                ResolveAuthoritativePlayerPositionFixed(conn, out _, out _, out int posFixedZ);
                if (conn.AvatarAggroSampleQueue.Count > 0)
                {
                    int advance = conn.AvatarAggroSampleQueue.Count;
                    for (int i = 0; i < advance; i++)
                    {
                        var (x, y) = conn.AvatarAggroSampleQueue.Dequeue();
                        conn.AggroSamplePosFixedX = x;
                        conn.AggroSamplePosFixedY = y;
                        CombatRuntime.Instance.TraverseAvatarMovementSampleFixed(avatarId, x, y, posFixedZ);
                    }
                }
                else
                    CombatRuntime.Instance.UpdatePlayerPositionFixed(avatarId, conn.AggroSamplePosFixedX, conn.AggroSamplePosFixedY, posFixedZ);
            }
        }

        private void InterruptTargetForKnockback(RRConnection conn, uint tick)
        {
            InterruptSelfCast(conn, tick);
            if (conn.HasActiveUseTarget)
                InterruptTargetSpell(conn, tick);
            if (conn.HasActiveUseTarget || conn.UseTargetMovingActive)
                StopPlayerUseTargetActionSlot(conn, "KnockBack::EnterKnockBack");
            // A charge can land during the wind-up. An already launched projectile
            // continues independently while the caster is displaced.
            if (conn.UsePositionActionMirrored && InterruptPendingSpell(conn, tick, conn.UsePositionSpellSequence))
                StopPlayerUsePositionAction(conn, tick, true, "KnockBack::EnterKnockBack");
        }

        private void StartPlayerStun(RRConnection conn, uint tick)
        {
            if (!conn.Knockback.TryStartStun()) return;

            InterruptPlayerAction(conn, tick, "Stun::start");
        }

        private void OnPlayerFearResolved(CombatPlayer player, int ticks, bool avoidCorners, bool giveBravery)
        {
            var conn = FindConnectionByAvatarEntityId(player.EntityId);
            if (conn?.Avatar == null || player.PlayerState == null ||
                !CombatRuntime.Instance.TryGetRoomRuntime(player.InstanceKey, out var room))
                return;
            int heading = conn.PlayerHeadingFixed;
            if (!conn.Fear.Start(ref conn.Knockback, room.RoomRng, player.EntityId, player.InstanceKey,
                player.PlayerState.GetActiveAttributeModifierValue("FEAR_RESIST"), ticks, avoidCorners, giveBravery, ref heading))
                return;
            conn.LivePlayerHeadingFixed = conn.PlayerHeadingFixed = heading;
            InterruptPlayerAction(conn, _combatTick, "Flee::initState");
        }

        private void InterruptPlayerSkills(RRConnection conn, uint tick, string source, TargetActionEnd end)
        {
            DiscardPendingUseTargetBehaviorAction(conn, source);
            DiscardPendingPlayerUsePositionWeaponBehaviorAction(conn, source);
            DiscardPendingPlayerSpellBehaviorAction(conn, 0, source);
            InterruptSelfCast(conn, tick);
            if (conn.HasActiveUseTarget)
                InterruptTargetSpell(conn, tick);
            if (conn.HasActiveUseTarget || conn.UseTargetMovingActive)
                StopPlayerUseTargetActionSlot(conn, source, end);
            if (conn.UsePositionActionMirrored)
            {
                InterruptPendingSpell(conn, tick, conn.UsePositionSpellSequence);
                StopPlayerUsePositionAction(conn, tick, true, source);
            }
        }

        private void InterruptPlayerAction(RRConnection conn, uint tick, string source)
        {
            InterruptPlayerSkills(conn, tick, source, TargetActionEnd.Stunned);

            ResolveAuthoritativePlayerPositionFixed(conn, out int x, out int y, out int z);
            StopFollowingClientAtCurrentPosition(conn, x, y, z, conn.PlayerHeadingFixed, source);
            conn.UnitFollowClientMoverMode = UnitMover.StoppedMode;
            conn.UnitFollowClientMovingThisFrame = false;
        }

        internal void BeginProjectileKnockbacks()
        {
            // Ordinary movement already ran. Only pushes created by the projectile pass
            // still have their first step pending before this update's unit actions.
            foreach (var conn in GetConnectionInsertionOrderSnapshot())
            {
                if (conn?.Avatar != null && conn.Knockback.Starting && !conn.Fear.Active)
                    AdvancePlayerKnockback(conn);
            }
        }

        internal void EnterPlayerKnockback(RRConnection conn, int x, int y, int z)
        {
            // A promoted cast and a push may enter on the same tick, before the avatar update.
            // Complete the cast's movement transition before retiring the displaced generation.
            if (conn.UsePositionActionMirrored && !conn.UsePositionWeaponAction
                && conn.UsePositionActionApplyTick == _combatTick && !conn.UsePositionActionStoppedFollowClient)
                StopIdleMovementForPositionCast(conn, _combatTick);
            byte before = conn.MovementGeneration;
            InterruptTargetForKnockback(conn, _combatTick);
            // Displacement starts a new movement generation even when a cast
            // or an approach already stopped the mover. Retire the old one once.
            StopFollowingClientAtCurrentPosition(conn, x, y, z, conn.PlayerHeadingFixed,
                "KnockBack::EnterKnockBack", retireGeneration: conn.MovementGeneration == before);
            conn.UnitFollowClientMoverMode = UnitMover.StoppedMode;
            conn.UnitFollowClientMovingThisFrame = false;
        }

        private bool AdvancePlayerKnockback(RRConnection conn)
        {
            if (!conn.Knockback.Active)
            {
                if (conn.Knockback.AdvanceRecovery())
                {
                    bool fleeing = conn.Fear.Active;
                    conn.Fear.End();
                    if (conn.IsSpawned && conn.UnitFollowClientClientControlEnabled)
                        RemarryClientToLogicalMovement(conn, fleeing ? "Flee::terminate" : "KnockBack::States-terminal");
                    conn.PlayerBehaviorActionStoppedTick = _combatTick;
                }
                if (!conn.Fear.Active) return true;
            }
            ResolveAuthoritativePlayerPositionFixed(conn, out int x, out int y, out int z);
            var map = ResolveUseTargetMovingPathMap(conn);
            if (map == null)
            {
                if (conn.Fear.Active) return true;
                conn.Knockback = default;
                return false;
            }
            if (conn.Knockback.Starting)
                EnterPlayerKnockback(conn, x, y, z);
            int nextX, nextY;
            if (conn.Fear.Active)
            {
                var state = GetPlayerState(conn.ConnId.ToString());
                if (state == null) return true;
                int heading = conn.PlayerHeadingFixed;
                int speed = state.CacheAvatarMovementSpeedPerFrame(false, out _, out _);
                conn.ReflectedAvatarMovingThisFrame = conn.Fear.Step(x, y, speed, USE_TARGET_AVATAR_TURN_RATE_FIXED,
                    ref heading, out nextX, out nextY);
                conn.LivePlayerHeadingFixed = conn.PlayerHeadingFixed = heading;
            }
            else if (!conn.Knockback.TryStep(x, y, out nextX, out nextY))
                return false;

            map.CastGroundRayFixed(x, y, z, nextX, nextY, out int groundX, out int groundY, out int groundZ);
            if (conn.Fear.Active)
                conn.Fear.Blocked = conn.ReflectedAvatarMovingThisFrame && groundX == x && groundY == y;
            groundZ = ResolveConnectionGroundHeightFixed(conn, map, groundX, groundY, groundZ);
            conn.PlayerPosFixedX = conn.LivePlayerPosFixedX = groundX;
            conn.PlayerPosFixedY = conn.LivePlayerPosFixedY = groundY;
            conn.PlayerPosFixedZ = conn.LivePlayerPosFixedZ = groundZ;
            SetReflectedAvatarPosition(conn, groundX, groundY, groundZ, conn.PlayerHeadingFixed, false);
            SetOwnerAckFollowClientPosition(conn, groundX, groundY, groundZ, conn.PlayerHeadingFixed, false);
            SetUnitFollowClientPosition(conn, groundX, groundY, groundZ, conn.PlayerHeadingFixed, false);
            CombatRuntime.Instance.UpdatePlayerPositionFixed(conn.Avatar.Id, groundX, groundY, groundZ);
            SyncReflectedAvatarCombatPosition(conn);
            return true;
        }

        private void AdvanceReflectedAvatarMovementSamples()
        {
            foreach (var conn in GetConnectionInsertionOrderSnapshot())
            {
                if (conn == null)
                    continue;
                conn.ReflectedAvatarMovingThisFrame = false;
                if (conn.Fear.BraveryTicks > 0) conn.Fear.BraveryTicks--;
                if (conn.Knockback.BlocksActions && conn.Avatar != null && AdvancePlayerKnockback(conn))
                    continue;
                SyncReflectedAvatarCombatPosition(conn);
                if (conn.AvatarSpawnUpdatesRemaining != 0 || conn.OwnerUnitBehaviorMoverMode != UnitMover.FollowClientMode)
                    continue;
                if (conn.ReflectedAvatarMovementIdleBatchBarrierPending)
                {
                    conn.ReflectedAvatarMovementIdleBatchBarrierPending = false;
                    continue;
                }
                if (conn.ReadyReflectedAvatarMovementSamples.Count == 0)
                    continue;

                var sample = conn.ReadyReflectedAvatarMovementSamples.Peek();
                if (conn.ReflectedAvatarMovementPostAdmissionBarrierPending)
                {
                    conn.ReflectedAvatarMovementPostAdmissionBarrierPending = false;
                    if ((sample.MoveType & 0x01) == 0 && !sample.RequiresAdmission)
                        continue;
                }
                PlayerState state = GetPlayerState(conn.ConnId.ToString());
                int stepFixed = CacheFollowClientSpeedPerFrame(state, sample.MoveType, out _, out _);
                int currentX = conn.HasReflectedAvatarPosition ? conn.ReflectedAvatarPosFixedX : conn.PlayerPosFixedX;
                int currentY = conn.HasReflectedAvatarPosition ? conn.ReflectedAvatarPosFixedY : conn.PlayerPosFixedY;
                int currentZ = conn.HasReflectedAvatarPosition ? conn.ReflectedAvatarPosFixedZ : conn.PlayerPosFixedZ;
                int currentHeading = conn.HasReflectedAvatarPosition ? conn.ReflectedAvatarHeadingFixed : conn.PlayerHeadingFixed;
                int nextHeading = UnitMover.InterpolateHeading(currentHeading, sample.Heading, USE_TARGET_AVATAR_TURN_RATE_FIXED);
                bool facingReached = nextHeading == sample.Heading;
                bool collided = ResolveFollowClientPositionFixed(conn, currentX, currentY, currentZ, sample.X, sample.Y, stepFixed,
                    out int nextX, out int nextY, out int nextZ);

                bool terminalRecord = (sample.MoveType & 0x01) != 0;
                bool consumed = stepFixed > 0 && !collided && facingReached;
                if (!terminalRecord)
                    conn.ReflectedAvatarUnitMoverMode = UnitMover.FollowClientMode;
                SetReflectedAvatarPosition(conn, nextX, nextY, nextZ, nextHeading, false);
                conn.ReflectedAvatarMovingThisFrame = stepFixed > 0 && (sample.X != currentX || sample.Y != currentY)
                    && (!terminalRecord || !consumed);
                SyncReflectedAvatarCombatPosition(conn);
                if (stepFixed > 0)
                {
                    conn.AvatarAggroSampleQueue.Enqueue((nextX, nextY));
                    CheckPendingPortalActivation(conn);
                }
                if (consumed)
                {
                    conn.ReadyReflectedAvatarMovementSamples.Dequeue();
                    conn.ReflectedAvatarMovementAppliedOrdinal = sample.Ordinal;
                    if (sample.RequiresAdmission)
                        conn.ReflectedAvatarMovementPostAdmissionBarrierPending = true;
                }
            }
        }

        private void SyncReflectedAvatarCombatPosition(RRConnection conn)
        {
            if (conn == null)
                return;
            uint avatarId = conn.SpawnedAvatarId;
            if (avatarId == 0)
                return;
            bool actionMoverOwnsUnitMover = ActionMirroredMoveToPointOwnsUnitMover(conn)
                && conn.HasOwnerAckFollowClientPosition;
            bool actionStoppedFollowingClient = conn.UsePositionActionStoppedFollowClient && conn.HasOwnerAckFollowClientPosition;
            bool actionHasPosition = actionMoverOwnsUnitMover || actionStoppedFollowingClient;
            bool logicalMoverHasPosition = !actionHasPosition && conn.HasUnitFollowClientPosition;
            int fixedX = actionHasPosition
                ? conn.OwnerAckFollowClientPosFixedX
                : logicalMoverHasPosition ? conn.UnitFollowClientPosFixedX : conn.PlayerPosFixedX;
            int fixedY = actionHasPosition
                ? conn.OwnerAckFollowClientPosFixedY
                : logicalMoverHasPosition ? conn.UnitFollowClientPosFixedY : conn.PlayerPosFixedY;
            int fixedZ = actionHasPosition
                ? conn.OwnerAckFollowClientPosFixedZ
                : logicalMoverHasPosition ? conn.UnitFollowClientPosFixedZ : conn.PlayerPosFixedZ;
            byte moverMode = actionStoppedFollowingClient ? UnitMover.StoppedMode : conn.UnitFollowClientMoverMode;
            CombatRuntime.Instance.UpdatePlayerClientSimulationPositionFixed(avatarId, fixedX, fixedY, fixedZ);
            CombatRuntime.Instance.UpdatePlayerClientSimulationMoverMode(
                avatarId,
                actionMoverOwnsUnitMover ? UnitMover.MoveToPointMode : moverMode);
            CombatRuntime.Instance.UpdatePlayerClientSimulationMovingThisFrame(
                avatarId,
                actionMoverOwnsUnitMover ? conn.OwnerAckFollowClientMovingThisFrame : logicalMoverHasPosition && conn.UnitFollowClientMovingThisFrame);
        }

        private void PromotePendingReflectedAvatarMovementSamples()
        {
            foreach (var conn in GetConnectionInsertionOrderSnapshot())
            {
                if (conn == null)
                    continue;
                while (conn.AdmittedReflectedAvatarMovementSamples.Count > 0)
                    conn.ReadyReflectedAvatarMovementSamples.Enqueue(conn.AdmittedReflectedAvatarMovementSamples.Dequeue());
                while (conn.HeldReflectedAvatarMovementSamples.Count > 0)
                    conn.AdmittedReflectedAvatarMovementSamples.Enqueue(conn.HeldReflectedAvatarMovementSamples.Dequeue());
                bool admissionBarrier = conn.AdmittedReflectedAvatarMovementSamples.Count > 0;
                bool initialStreamBarrier = false;
                while (conn.PendingReflectedAvatarMovementSamples.Count > 0)
                {
                    var sample = conn.PendingReflectedAvatarMovementSamples.Dequeue();
                    if (sample.RequiresAdmission)
                    {
                        admissionBarrier = true;
                        initialStreamBarrier = !sample.TerminalRestartAdmission;
                    }
                    if (admissionBarrier)
                    {
                        if (initialStreamBarrier)
                            conn.HeldReflectedAvatarMovementSamples.Enqueue(sample);
                        else
                            conn.AdmittedReflectedAvatarMovementSamples.Enqueue(sample);
                    }
                    else
                        conn.ReadyReflectedAvatarMovementSamples.Enqueue(sample);
                }
            }
        }

        private static void SetReflectedAvatarPosition(RRConnection conn, int fixedX, int fixedY, int fixedZ, int headingFixed, bool clearQueuedSamples)
        {
            SetAvatarPositionLanes(conn, fixedX, fixedY, fixedZ, headingFixed, clearQueuedSamples, true);
        }

        private static void SetAvatarPositionLanes(RRConnection conn, int fixedX, int fixedY, int fixedZ, int headingFixed, bool clearQueuedSamples, bool updateObservedMover)
        {
            if (conn == null)
                return;
            if (clearQueuedSamples)
            {
                conn.PendingReflectedAvatarMovementSamples.Clear();
                conn.HeldReflectedAvatarMovementSamples.Clear();
                conn.AdmittedReflectedAvatarMovementSamples.Clear();
                conn.ReadyReflectedAvatarMovementSamples.Clear();
                conn.ReflectedAvatarMovementStreamAdmitted = false;
                conn.ReflectedAvatarMovementTerminalRestartPending = false;
                conn.ReflectedAvatarMovementPostAdmissionBarrierPending = false;
                conn.ReflectedAvatarMovementIdleBatchBarrierPending = false;
                conn.ReflectedAvatarMovementReceivedOrdinal = 0;
                conn.ReflectedAvatarMovementAppliedOrdinal = 0;
                conn.ReflectedAvatarUnitMoverMode = UnitMover.StoppedMode;
                conn.OwnerUnitBehaviorMoverMode = UnitMover.StoppedMode;
                SetOwnerAckFollowClientPosition(conn, fixedX, fixedY, fixedZ, headingFixed, true);
                if (updateObservedMover)
                    SetUnitFollowClientPosition(conn, fixedX, fixedY, fixedZ, headingFixed, true);
            }
            else if (!conn.HasOwnerAckFollowClientPosition)
                SetOwnerAckFollowClientPosition(conn, fixedX, fixedY, fixedZ, headingFixed, false);
            if (updateObservedMover && !conn.HasUnitFollowClientPosition)
                SetUnitFollowClientPosition(conn, fixedX, fixedY, fixedZ, headingFixed, false);
            conn.HasReflectedAvatarPosition = true;
            conn.ReflectedAvatarPosFixedX = fixedX;
            conn.ReflectedAvatarPosFixedY = fixedY;
            conn.ReflectedAvatarPosFixedZ = fixedZ;
            conn.ReflectedAvatarHeadingFixed = headingFixed;
        }

        private static void SetOwnerAckFollowClientPosition(RRConnection conn, int fixedX, int fixedY, int fixedZ, int headingFixed, bool clearQueuedSamples)
        {
            if (conn == null)
                return;
            if (clearQueuedSamples)
            {
                conn.OwnerAckFollowClientMovementSamples.Clear();
                conn.OwnerAckFollowClientReceivedOrdinal = 0;
                conn.OwnerAckFollowClientAppliedOrdinal = 0;
                conn.OwnerAckFollowClientMovingThisFrame = false;
            }
            conn.HasOwnerAckFollowClientPosition = true;
            conn.OwnerAckFollowClientPosFixedX = fixedX;
            conn.OwnerAckFollowClientPosFixedY = fixedY;
            conn.OwnerAckFollowClientPosFixedZ = fixedZ;
            conn.OwnerAckFollowClientHeadingFixed = headingFixed;
            conn.OwnerAckFollowClientMovingThisFrame = false;
            SyncOwnerAckFollowClientCurrentState(conn);
        }

        private static void SyncUnitBehaviorPredictedLocation2D(RRConnection conn)
        {
            if (conn?.Avatar == null || conn.Avatar.Id <= 0)
                return;
            int fixedX;
            int fixedY;
            if (conn.UnitFollowClientMovementSamples.Count > 0)
            {
                var sample = conn.UnitFollowClientMovementSamples.Last();
                fixedX = sample.X;
                fixedY = sample.Y;
            }
            else if (conn.HasUnitFollowClientPosition)
            {
                fixedX = conn.UnitFollowClientPosFixedX;
                fixedY = conn.UnitFollowClientPosFixedY;
            }
            else
            {
                fixedX = conn.PlayerPosFixedX;
                fixedY = conn.PlayerPosFixedY;
            }
            CombatRuntime.Instance.UpdatePlayerPredictedLocation2DFixed((uint)conn.Avatar.Id, fixedX, fixedY);
        }

        private static byte ResolveOwnerAckFollowClientMoverMode(RRConnection conn)
        {
            if (conn == null)
                return UnitMover.StoppedMode;
            if (ActionMirroredMoveToPointOwnsUnitMover(conn))
                return UnitMover.MoveToPointMode;
            if (conn.UsePositionActionMirrored && conn.UsePositionActionStoppedFollowClient)
                return UnitMover.StoppedMode;
            if (conn.UseTargetMovingActionMirrored && conn.UseTargetMovingUsing)
                return UnitMover.StoppedMode;
            return conn.ReflectedAvatarUnitMoverMode;
        }

        private static void SyncOwnerAckFollowClientCurrentState(RRConnection conn)
        {
            if (conn?.Avatar == null || conn.Avatar.Id <= 0)
                return;
            int fixedX = conn.HasOwnerAckFollowClientPosition
                ? conn.OwnerAckFollowClientPosFixedX
                : conn.PlayerPosFixedX;
            int fixedY = conn.HasOwnerAckFollowClientPosition
                ? conn.OwnerAckFollowClientPosFixedY
                : conn.PlayerPosFixedY;
            int fixedZ = conn.HasOwnerAckFollowClientPosition
                ? conn.OwnerAckFollowClientPosFixedZ
                : conn.PlayerPosFixedZ;
            bool movingThisFrame = conn.HasOwnerAckFollowClientPosition
                && conn.OwnerAckFollowClientMovingThisFrame;
            CombatRuntime.Instance.UpdatePlayerOwnerAckFollowClientStateFixed(
                (uint)conn.Avatar.Id,
                fixedX,
                fixedY,
                fixedZ,
                movingThisFrame,
                ResolveOwnerAckFollowClientMoverMode(conn));
        }

        private static void SetUnitFollowClientPosition(RRConnection conn, int fixedX, int fixedY, int fixedZ, int headingFixed, bool clearQueuedSamples)
        {
            if (conn == null)
                return;
            if (clearQueuedSamples)
            {
                conn.UnitFollowClientMovementSamples.Clear();
                conn.UnitFollowClientReceivedOrdinal = 0;
                conn.UnitFollowClientAppliedOrdinal = 0;
                conn.UnitFollowClientMovingThisFrame = false;
                conn.UnitFollowClientMoverMode = UnitMover.StoppedMode;
            }
            conn.HasUnitFollowClientPosition = true;
            conn.UnitFollowClientPosFixedX = fixedX;
            conn.UnitFollowClientPosFixedY = fixedY;
            conn.UnitFollowClientPosFixedZ = fixedZ;
            conn.UnitFollowClientHeadingFixed = headingFixed;
            SyncUnitBehaviorPredictedLocation2D(conn);
            SyncUnitFollowClientCurrentState(conn);
        }

        private static void SyncUnitFollowClientCurrentState(RRConnection conn)
        {
            if (conn?.Avatar == null || conn.Avatar.Id <= 0)
                return;
            int fixedX = conn.HasUnitFollowClientPosition ? conn.UnitFollowClientPosFixedX : conn.PlayerPosFixedX;
            int fixedY = conn.HasUnitFollowClientPosition ? conn.UnitFollowClientPosFixedY : conn.PlayerPosFixedY;
            int fixedZ = conn.HasUnitFollowClientPosition ? conn.UnitFollowClientPosFixedZ : conn.PlayerPosFixedZ;
            CombatRuntime.Instance.UpdatePlayerUnitFollowClientStateFixed(
                (uint)conn.Avatar.Id,
                fixedX,
                fixedY,
                fixedZ,
                conn.HasUnitFollowClientPosition && conn.UnitFollowClientMovingThisFrame);
        }

        private static void ResetReflectedAvatarPosition(RRConnection conn)
        {
            if (conn == null)
                return;
            conn.Knockback = default;
            conn.Fear = default;
            conn.AvatarSpawnUpdatesRemaining = 0;
            conn.UsePositionActionMirrored = false;
            conn.UsePositionActionStoppedFollowClient = false;
            conn.UsePositionActionComponentId = 0;
            conn.UsePositionManipulatorId = 0;
            conn.UsePositionActionSessionId = 0;
            conn.UsePositionActionTargetFixedX = 0;
            conn.UsePositionActionTargetFixedY = 0;
            conn.UsePositionActionTargetFixedZ = 0;
            conn.UsePositionActionApplyTick = 0;
            conn.UsePositionActionBusyUntilTick = 0;
            conn.UsePositionWeaponAction = false;
            conn.UsePositionActionAdmissionFollowClientRecords = 0;
            conn.PendingReflectedAvatarMovementSamples.Clear();
            conn.HeldReflectedAvatarMovementSamples.Clear();
            conn.AdmittedReflectedAvatarMovementSamples.Clear();
            conn.ReadyReflectedAvatarMovementSamples.Clear();
            conn.ReflectedAvatarMovementStreamAdmitted = false;
            conn.ReflectedAvatarMovementTerminalRestartPending = false;
            conn.ReflectedAvatarMovementPostAdmissionBarrierPending = false;
            conn.ReflectedAvatarMovementIdleBatchBarrierPending = false;
            conn.ReflectedAvatarMovementReceivedOrdinal = 0;
            conn.ReflectedAvatarMovementAppliedOrdinal = 0;
            conn.OwnerAckFollowClientMovementSamples.Clear();
            conn.OwnerAckFollowClientReceivedOrdinal = 0;
            conn.OwnerAckFollowClientAppliedOrdinal = 0;
            conn.HasOwnerAckFollowClientPosition = false;
            conn.OwnerAckFollowClientMovingThisFrame = false;
            conn.UnitFollowClientMovementSamples.Clear();
            conn.UnitFollowClientReceivedOrdinal = 0;
            conn.UnitFollowClientAppliedOrdinal = 0;
            conn.HasUnitFollowClientPosition = false;
            conn.UnitFollowClientMovingThisFrame = false;
            conn.UnitFollowClientMoverMode = UnitMover.StoppedMode;
            conn.UnitFollowClientWriterStateInitialized = false;
            conn.UnitFollowClientClientControlEnabled = true;
            conn.UnitFollowClientFollowingClient = true;
            conn.UnitFollowClientActionActive = false;
            conn.UseTargetMovingUnitFollowClientWaitActive = false;
            conn.UseTargetMovingUnitFollowClientWaitThroughOrdinal = 0;
            conn.UseTargetMovingInputAdmitted = true;
            SyncUnitBehaviorPredictedLocation2D(conn);
            SyncOwnerAckFollowClientCurrentState(conn);
            SyncUnitFollowClientCurrentState(conn);
            conn.HasReflectedAvatarPosition = false;
            conn.ReflectedAvatarUnitMoverMode = UnitMover.StoppedMode;
            conn.OwnerUnitBehaviorMoverMode = UnitMover.StoppedMode;
            conn.ReflectedAvatarMovingThisFrame = false;
        }

        private void HandleClientMove(RRConnection conn, LEReader reader, ushort componentId)
        {
            if (conn == null
                || !conn.IsConnected
                || !conn.IsSpawned
                || !conn.TickUpdatesActive
                || !conn.AllowFlush
                || conn.UnitBehaviorId == 0
                || componentId != conn.UnitBehaviorId)
            {
                Debug.LogError($"[MOVE] state=discarded component={componentId} current={conn?.UnitBehaviorId ?? 0} spawned={conn?.IsSpawned ?? false} ticks={conn?.TickUpdatesActive ?? false} flush={conn?.AllowFlush ?? false} sourceFunction=ClientEntityManager::processMessage@0x005DA460 roomEpoch=inactive-or-mismatched");
                return;
            }
            try
            {
                byte sessionId = reader.ReadByte();
                byte moveCount = reader.ReadByte();
                byte[] rawMoveData = reader.ReadBytes(moveCount * UnitMoverUpdateRecordSize);
                TryConsumeClientEntitySynchInfoSuffix(conn, reader, "MOVE-ENTITY-SYNCH-INFO");
                conn.SessionID = sessionId;
                SendLocalPlayerMovementAck(conn, sessionId, moveCount, rawMoveData);
                BroadcastPlayerMovement(conn, sessionId, moveCount, rawMoveData);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[MOVE] state=failed message='{ex.Message}'");
            }
        }

        private static void QueueAcceptedReflectedAvatarMovementSamples(
            RRConnection conn, IReadOnlyList<(byte MoveType, int Heading, int X, int Y)> samples)
        {
            if (!conn.HasReflectedAvatarPosition)
                SetReflectedAvatarPosition(conn, conn.PlayerPosFixedX, conn.PlayerPosFixedY, conn.PlayerPosFixedZ, conn.PlayerHeadingFixed, false);
            bool reflectedStreamAdmitted = conn.ReflectedAvatarMovementStreamAdmitted;
            bool terminalRestartPending = conn.ReflectedAvatarMovementTerminalRestartPending;
            bool reflectedQueuesEmpty = conn.PendingReflectedAvatarMovementSamples.Count == 0
                && conn.HeldReflectedAvatarMovementSamples.Count == 0
                && conn.AdmittedReflectedAvatarMovementSamples.Count == 0
                && conn.ReadyReflectedAvatarMovementSamples.Count == 0;
            if (reflectedStreamAdmitted && reflectedQueuesEmpty)
                conn.ReflectedAvatarMovementIdleBatchBarrierPending = true;
            foreach (var (moveType, heading, posX, posY) in samples)
            {
                bool terminalRecord = (moveType & 0x01) != 0;
                bool requiresAdmission = !reflectedStreamAdmitted && !terminalRecord;
                bool terminalRestartAdmission = requiresAdmission && terminalRestartPending;
                ulong ordinal = ++conn.ReflectedAvatarMovementReceivedOrdinal;
                conn.PendingReflectedAvatarMovementSamples.Enqueue((moveType, WrapHeadingFixed(heading), posX, posY, requiresAdmission, terminalRestartAdmission, ordinal));
                reflectedStreamAdmitted = !terminalRecord;
                terminalRestartPending = terminalRecord;
            }
            conn.ReflectedAvatarMovementStreamAdmitted = reflectedStreamAdmitted;
            conn.ReflectedAvatarMovementTerminalRestartPending = terminalRestartPending;
        }

        private void ApplyResolvedOwnerMovement(RRConnection conn, int fixedX, int fixedY, int fixedZ, int heading, bool moving)
        {
            int previousFixedX = conn.PlayerPosFixedX;
            int previousFixedY = conn.PlayerPosFixedY;
            bool positionChanged = !conn.HasLivePlayerPosition || fixedX != previousFixedX || fixedY != previousFixedY;
            bool clientDrivenApproach = conn.UseTargetMovingActive && !conn.UseTargetMovingActionMirrored;
            if (clientDrivenApproach)
            {
                if (TryResolveUseTargetMovingTargetFixedReadOnly(conn, out int targetFixedX, out int targetFixedY, out string lostReason))
                {
                    long beforeSq = DistanceSqFixed(previousFixedX, previousFixedY, targetFixedX, targetFixedY);
                    long afterSq = DistanceSqFixed(fixedX, fixedY, targetFixedX, targetFixedY);
                    if (ShouldEndClientDrivenTargetApproachForOwnerMove(positionChanged, beforeSq, afterSq))
                        CancelUseTargetMoving(conn, "client-move");
                }
                else
                {
                    CancelUseTargetMoving(conn, lostReason ?? "target-lost");
                }
            }
            if (positionChanged && IsZoneSpawnInvulnerabilityActive(conn))
                ClearZoneSpawnInvulnerability(conn, "MOVE");
            conn.PlayerPosFixedX = fixedX;
            conn.PlayerPosFixedY = fixedY;
            conn.PlayerPosFixedZ = fixedZ;
            conn.PlayerHeadingFixed = heading;
            conn.HasLivePlayerPosition = true;
            conn.LivePlayerPosFixedX = fixedX;
            conn.LivePlayerPosFixedY = fixedY;
            conn.LivePlayerPosFixedZ = fixedZ;
            conn.LivePlayerHeadingFixed = heading;
            conn.LivePlayerMovingThisFrame = moving;
            if (clientDrivenApproach && conn.UseTargetMovingActive && !conn.UseTargetMovingActionMirrored)
            {
                SyncUseTargetMovingFixedState(conn);
                conn.UseTargetMovingClientDriven = true;
            }
        }

        private const int UnitMoverUpdateRecordSize = 13;

        private static int Fixed32Multiply(int left, int right)
        {
            return unchecked((int)(((long)left * right) >> 8));
        }

        private static int Fixed32Divide(int numerator, int denominator)
        {
            if (denominator == 0) return 0;
            return unchecked((int)(((long)numerator << 8) / denominator));
        }

        private int ResolveStockUnitOnDeadExperienceF32(Combat.Monster monster)
        {
            if (monster == null) return 0;
            if (monster.FactionID == 0 || monster.FactionID == 2 || monster.FactionID == 1000 || !monster.UnitDescIsAlive)
                return 0;
            if (monster.StockUnitLifespanF32 != -0x100 && monster.StockUnitLifespanF32 != 0
                && monster.StockUnitLifespanTicksRemaining == 0)
                return 0;
            int difficultyF32 = monster.DifficultyF32;
            int experienceValueMultF32 = monster.ExperienceValueMultF32;
            int experienceF32 = Fixed32Multiply(difficultyF32, experienceValueMultF32);
            if (experienceF32 <= 0) return 0;
            int experienceModF32 = GCDatabase.Instance.GetRequiredKnobFixed32("ExperienceMod");
            return Fixed32Multiply(experienceF32, experienceModF32);
        }

        private uint ResolveHeroOnAddExperience(RRConnection conn, Combat.Monster monster, PlayerState playerState, int experienceF32, uint sourceLevel)
        {
            if (monster == null || playerState == null || experienceF32 <= 0) return 0;
            int playerLevel = playerState.Level;
            int stockUnitLevel = unchecked((int)sourceLevel);
            if (playerLevel <= 0 || stockUnitLevel <= playerLevel - 5)
                return 0;

            int effectiveLevel = Math.Min(stockUnitLevel, playerLevel);
            int ratioF32 = Fixed32Divide(unchecked(effectiveLevel << 8), unchecked(playerLevel << 8));
            int appliedF32 = Fixed32Multiply(experienceF32, ratioF32);

            bool isFree = conn != null && !string.IsNullOrEmpty(conn.LoginName) && IsPlayerFree(conn.LoginName);
            if (isFree)
            {
                int freeMultF32 = GCDatabase.Instance.GetRequiredKnobFixed32("FreePlayerExperienceMult");
                appliedF32 = Fixed32Multiply(appliedF32, freeMultF32);
            }

            int experienceMod = checked(playerState.ExperienceModPercent + playerState.GetActiveAttributeModifierValue("EXPMOD"));
            int clientExperience = unchecked(appliedF32 * 100) >> 8;
            uint scaledExperience = unchecked((uint)(clientExperience * experienceMod));
            uint result = scaledExperience / 100u;
            Debug.LogError($"[XP-CLIENT] monster={monster.Name}#{monster.EntityId} experienceF32={experienceF32} difficultyF32={monster.DifficultyF32} experienceValueMultF32={monster.ExperienceValueMultF32} sourceLevel={stockUnitLevel} playerLevel={playerLevel} effectiveLevel={effectiveLevel} ratioF32={ratioF32} expMod={experienceMod} free={isFree} appliedF32={appliedF32} clientExperience={clientExperience} effectiveXP={result}");
            return result;
        }

        private void SendLocalPlayerMovementAck(RRConnection conn, byte sessionId, byte moveCount, byte[] rawMoveData)
        {
            if (conn == null || !conn.IsConnected || conn.UnitBehaviorId == 0) return;
            if (!TryNormalizeUnitMoverUpdateData(moveCount, rawMoveData, out byte safeMoveCount, out byte[] safeMoveData)) return;
            ushort unitBehaviorId = (ushort)conn.UnitBehaviorId;
            byte[] admittedMoveData = (byte[])safeMoveData.Clone();
            conn.MessageQueue.EnqueueDeferred(() => BuildLocalPlayerMovementAck(conn, unitBehaviorId, sessionId, safeMoveCount, admittedMoveData), componentId: unitBehaviorId);
        }

        private byte[] BuildLocalPlayerMovementAck(RRConnection conn, ushort unitBehaviorId, byte sessionId, byte moveCount, byte[] moveData)
        {
            if (conn == null || !conn.IsConnected || unitBehaviorId == 0)
                return null;
            var writer = new LEWriter();
            writer.WriteByte(0x35);
            writer.WriteUInt16(unitBehaviorId);
            writer.WriteByte(0x65);
            writer.WriteByte(sessionId);
            writer.WriteByte(moveCount);
            writer.WriteBytes(moveData);
            if (!TryWriteEntitySynchForComponent(conn, writer, unitBehaviorId, 0x65, EntitySynchInfoContext.MoverAck, "WorldMoverAck"))
                return null;
            return writer.ToArray();
        }

        private static bool TryNormalizeUnitMoverUpdateData(byte moveCount, byte[] rawMoveData, out byte safeMoveCount, out byte[] safeMoveData)
        {
            safeMoveCount = 0;
            safeMoveData = Array.Empty<byte>();
            if (moveCount == 0 || rawMoveData == null) return false;
            int count = Math.Min(moveCount, rawMoveData.Length / UnitMoverUpdateRecordSize);
            if (count == 0) return false;

            safeMoveCount = (byte)count;
            int length = count * UnitMoverUpdateRecordSize;
            safeMoveData = length == rawMoveData.Length ? rawMoveData : rawMoveData.AsSpan(0, length).ToArray();

            // The mover compares its interpolated heading to the queued value for exact equality.
            // Send the same single-turn angle to the owner, the simulation and peers.
            for (int offset = 1; offset < length; offset += UnitMoverUpdateRecordSize)
            {
                int heading = BinaryPrimitives.ReadInt32LittleEndian(rawMoveData.AsSpan(offset));
                if ((uint)heading < UnitMover.FullCircleFixed) continue;
                if (ReferenceEquals(safeMoveData, rawMoveData))
                    safeMoveData = (byte[])rawMoveData.Clone();
                BinaryPrimitives.WriteInt32LittleEndian(safeMoveData.AsSpan(offset), WrapHeadingFixed(heading));
            }
            return true;
        }

        private static bool TryGetLastUnitMoverUpdateRecord(byte moveCount, byte[] rawMoveData, out byte[] record)
        {
            record = Array.Empty<byte>();
            if (!TryNormalizeUnitMoverUpdateData(moveCount, rawMoveData, out byte safeMoveCount, out byte[] safeMoveData)) return false;
            int offset = (safeMoveCount - 1) * UnitMoverUpdateRecordSize;
            if (offset < 0 || offset + UnitMoverUpdateRecordSize > safeMoveData.Length) return false;
            record = new byte[UnitMoverUpdateRecordSize];
            Buffer.BlockCopy(safeMoveData, offset, record, 0, UnitMoverUpdateRecordSize);
            return true;
        }

    }
}
