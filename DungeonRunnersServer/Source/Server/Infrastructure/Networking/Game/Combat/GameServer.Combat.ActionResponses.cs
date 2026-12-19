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
    private bool SendUseTargetActionResponse(RRConnection conn, ushort componentId, byte responseId, byte manipulatorId, byte useFlags, ushort targetId, EntitySynchInfoContext actionResponseContext, string actionResponseEntitySynchInfoTag, string reason, string instanceKey)
    {
        if (conn == null || componentId == 0)
            return false;

        conn.MessageQueue.EnqueueDeferred(
            () => BuildUseTargetActionResponse(
                conn,
                componentId,
                responseId,
                manipulatorId,
                useFlags,
                targetId,
                actionResponseContext,
                actionResponseEntitySynchInfoTag,
                reason,
                instanceKey),
            componentId: componentId);
        return true;
    }

    private byte[] BuildUseTargetActionResponse(RRConnection conn, ushort componentId, byte responseId, byte manipulatorId, byte useFlags, ushort targetId, EntitySynchInfoContext actionResponseContext, string actionResponseEntitySynchInfoTag, string reason, string instanceKey)
    {
        if (componentId == 0 || !IsPendingConnectionInstanceCurrent(conn, instanceKey))
            return Array.Empty<byte>();

        var actionResponseMessage = new LEWriter();
        actionResponseMessage.WriteByte(0x35);
        actionResponseMessage.WriteUInt16(componentId);
        actionResponseMessage.WriteByte(0x01);
        actionResponseMessage.WriteByte(responseId);
        actionResponseMessage.WriteByte(0x50);
        actionResponseMessage.WriteByte(manipulatorId);
        actionResponseMessage.WriteByte(useFlags);
        actionResponseMessage.WriteUInt16(targetId);

        if (!TryWriteEntitySynchForComponent(conn, actionResponseMessage, componentId, 0x01, actionResponseContext, actionResponseEntitySynchInfoTag))
            return Array.Empty<byte>();

        PlayerState state = GetPlayerState(conn.ConnId.ToString());
        Debug.LogError($"[ATTACK] action=buildActionResponse reason={reason} target={targetId} component={componentId} responseId={responseId} manip={manipulatorId} flags={useFlags} playerHp={state?.EntitySynchInfoHP ?? 0}");
        return actionResponseMessage.ToArray();
    }

    private bool TryBuildUseTargetActionFailure(RRConnection conn, ushort componentId, byte responseId, out byte[] message, long admissionSequence = 0)
    {
        message = Array.Empty<byte>();
        if (conn == null || componentId == 0)
            return false;
        if (admissionSequence > 0 && conn.LastPlayerUseTargetActionSequence != admissionSequence)
            return false;

        var actionFailureMessage = new LEWriter();
        actionFailureMessage.WriteByte(0x35);
        actionFailureMessage.WriteUInt16(componentId);
        actionFailureMessage.WriteByte(0x03);
        actionFailureMessage.WriteByte(responseId);
        if (!TryWriteEntitySynchForComponent(conn, actionFailureMessage, componentId, 0x03, EntitySynchInfoContext.ControlAck, "USE-TARGET-FAILED"))
            return false;

        message = actionFailureMessage.ToArray();
        return true;
    }

    private bool SendUseTargetActionFailure(RRConnection conn, ushort componentId, byte responseId, string reason, long admissionSequence = 0, string instanceKey = null)
    {
        if (conn == null || componentId == 0)
            return false;

        conn.MessageQueue.EnqueueDeferred(
            () => (instanceKey == null || IsPendingConnectionInstanceCurrent(conn, instanceKey))
                && TryBuildUseTargetActionFailure(conn, componentId, responseId, out byte[] message, admissionSequence)
                ? message
                : Array.Empty<byte>(),
            componentId: componentId);
        Debug.LogError($"[ATTACK] action=enqueueActionFailure reason={reason} component={componentId} responseId={responseId} admissionSequence={admissionSequence} writerSnapshot=True");
        return true;
    }

    private bool TryBuildUsePositionActionFailure(RRConnection conn, ushort componentId, byte responseId, out byte[] message)
    {
        message = Array.Empty<byte>();
        if (conn == null || componentId == 0)
            return false;

        var actionFailureMessage = new LEWriter();
        actionFailureMessage.WriteByte(0x35);
        actionFailureMessage.WriteUInt16(componentId);
        actionFailureMessage.WriteByte(0x03);
        actionFailureMessage.WriteByte(responseId);
        if (!TryWriteEntitySynchForComponent(conn, actionFailureMessage, componentId, 0x03, EntitySynchInfoContext.ControlAck, "USE-POSITION-FAILED"))
            return false;

        message = actionFailureMessage.ToArray();
        return true;
    }

    private bool SendUsePositionActionFailure(RRConnection conn, ushort componentId, byte responseId, string reason)
    {
        if (conn == null || componentId == 0)
            return false;

        conn.MessageQueue.EnqueueDeferred(
            () => TryBuildUsePositionActionFailure(conn, componentId, responseId, out byte[] message)
                ? message
                : Array.Empty<byte>(),
            componentId: componentId);
        Debug.LogError($"[SPELL-0x51] action=enqueueActionFailure reason={reason} component={componentId} responseId={responseId} writerSnapshot=True");
        return true;
    }
}
