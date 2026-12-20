using System;
using System.Runtime.CompilerServices;
using DungeonRunners.Combat;
using DungeonRunners.Utilities;

namespace DungeonRunners.Networking
{
    public partial class GameServer
    {
        private sealed record ActivationPosition(int X, int Y, ushort Target, byte Response, byte Generation);

        private static ActivationPosition CaptureActivation(RRConnection conn, int x, int y) =>
            new(x, y, conn.HasActiveUseTarget && conn.UseTargetMovingActive && conn.UseTargetMovingMoverStarted
                && !conn.ActiveUseTargetStartedWeaponUse ? conn.ActiveUseTargetId : (ushort)0,
                conn.ActiveUseTargetResponseId, conn.MovementGeneration);

        private readonly ConditionalWeakTable<byte[], ActivationPosition> _activationPositions = new();

        // The chest or drop can disappear before the simulation processes Activate.
        // Capture the position with this response so ID reuse cannot turn the player.
        private byte[] TrackActivationFacing(byte[] message, ActivationPosition position)
        {
            if (message.Length != 0)
                _activationPositions.Add(message, position);
            return message;
        }

        internal bool QueueFacingActivation(RRConnection conn, ushort behaviorId, ushort targetId,
            byte responseId, byte sessionId, int targetX, int targetY, Func<RRConnection, LEWriter, bool> writeSynch)
        {
            var position = CaptureActivation(conn, targetX, targetY);
            return QueueSimulationComponentUpdate(conn, behaviorId, () =>
                TrackActivationFacing(BuildActivationResponse(conn, behaviorId, targetId, responseId, sessionId, writeSynch),
                    position));
        }

        private void CompleteImmediateActivation(RRConnection conn, byte[] message)
        {
            _activationPositions.TryGetValue(message, out var position);
            // The interaction is committed. Activate cannot take the mover
            // until the weapon finishes. Keep only the admitted facing target.
            if (position != null && conn.HasActiveUseTarget && conn.ActiveUseTargetStartedWeaponUse
                && position.Generation == conn.MovementGeneration && !conn.Knockback.BlocksActions)
            {
                conn.ActivationAfterWeapon = (position.X, position.Y, position.Generation);
                return;
            }
            if (position != null && position.Target != 0 && conn.HasActiveUseTarget
                && conn.ActiveUseTargetId == position.Target && conn.ActiveUseTargetResponseId == position.Response
                && conn.MovementGeneration == position.Generation && !conn.ActiveUseTargetStartedWeaponUse
                && conn.UseTargetMovingActive && conn.UseTargetMovingMoverStarted)
            {
                ClearUseTargetAndReleaseControl(conn, "Activate::replace-approach",
                    conn.ActiveUseTargetComponentId, sendClientControlReset: false);
                RestoreMovementAfterActivation(conn);
            }
            CompleteActivationMovement(conn, position?.X, position?.Y);
        }

        private void CompleteActivationMovement(RRConnection conn, int? targetX, int? targetY)
        {
            // Activate stops FollowClient only when no movement samples remain.
            // Its response may contain the item removal in the same message.
            if (conn.OwnerUnitBehaviorMoverMode != UnitMover.FollowClientMode
                || conn.OwnerAckFollowClientMovementSamples.Count != 0
                || !conn.UnitFollowClientClientControlEnabled || conn.UseTargetMovingActive)
                return;
            int x = conn.HasOwnerAckFollowClientPosition ? conn.OwnerAckFollowClientPosFixedX : conn.PlayerPosFixedX;
            int y = conn.HasOwnerAckFollowClientPosition ? conn.OwnerAckFollowClientPosFixedY : conn.PlayerPosFixedY;
            int z = conn.HasOwnerAckFollowClientPosition ? conn.OwnerAckFollowClientPosFixedZ : conn.PlayerPosFixedZ;
            int heading = conn.HasOwnerAckFollowClientPosition ? conn.OwnerAckFollowClientHeadingFixed : conn.PlayerHeadingFixed;
            // Activate::States calls FaceTarget immediately after stopping the mover.
            if (targetX is int tx && targetY is int ty && (tx != x || ty != y))
                heading = UnitMover.GetDestHeadingFixed(tx - x, ty - y);
            StopFollowingClientAtCurrentPosition(conn, x, y, z, heading, "Activate::States/StopMoving");
            RemarryAvatarMovementLanes(conn, "Activate::States", ResolveCanonicalUnitFollowClientViewer(conn) == null);
        }
    }
}
