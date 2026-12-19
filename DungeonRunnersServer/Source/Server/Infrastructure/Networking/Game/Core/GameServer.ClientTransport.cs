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

namespace DungeonRunners.Networking;

public partial class GameServer
{
    private IEnumerator AcceptClientsCoroutine()
    {
        while (_isRunning)
        {
            if (_listener.Pending())
            {
                TcpClient client = _listener.AcceptTcpClient();
                client.NoDelay = true;
                var endpoint = (System.Net.IPEndPoint)client.Client.RemoteEndPoint;
                string remoteIP = endpoint.Address.IsIPv4MappedToIPv6
                    ? endpoint.Address.MapToIPv4().ToString()
                    : endpoint.Address.ToString();
                Debug.LogError($"[GAME-PORT] Connection from {remoteIP}:{endpoint.Port}");

                string queueUser = QueueConnection.CheckAndConsumeQueueIP(remoteIP);
                if (queueUser != null)
                {
                    Debug.LogError($"[QUEUE]  Queue connection from {remoteIP} for {queueUser} on GAME port");
                }

                int connId = _nextConnId++;
                NetworkStream stream = client.GetStream();
                var conn = new RRConnection(connId, client, stream);
                if (queueUser != null)
                    conn.LoginName = queueUser;
                _connections.Add(conn);
                Debug.Log($"Client {connId} connected from {client.Client.RemoteEndPoint}");
                ServerRuntime.RunRoutine(this, HandleClientCoroutine(conn));
            }
            yield return null;
        }
    }

    private IEnumerator HandleClientCoroutine(RRConnection conn)
    {
        if (conn.LoginName != null)
        {
            LoadAccountFlags(conn.LoginName);
        }

        while (_isRunning && conn.IsConnected && conn.Client.Connected)
        {
            try
            {
                if (conn.Client.Client.Poll(0, System.Net.Sockets.SelectMode.SelectRead) && !conn.Stream.DataAvailable)
                {
                    Debug.LogError($"[CLIENT] Connection {conn.ConnId} dead (poll detected)");
                    break;
                }
            }
            catch (Exception ex)
            {
                Debug.LogError($"[GAME-SERVER] handleClient conn={conn.ConnId} state=failed message='{ex.Message}' stack='{ex.StackTrace}'");
            }
            yield return null;
        }
        Debug.Log($"Client {conn.ConnId} disconnected");
        QueueConnection.PlayerDisconnected();
        bool disconnectSnapshotOwned = false;
        uint disconnectCharacterId = conn.CharSqlId;
        if (conn.LoginAdmitted)
        {
            bool hasSelectedCharacter = disconnectCharacterId != 0
                || (!string.IsNullOrWhiteSpace(conn.LoginName) && _activeCharacter.ContainsKey(conn.LoginName));
            if (!hasSelectedCharacter)
            {
                disconnectSnapshotOwned = true;
            }
            else if (TryCaptureDisconnectCharacterSnapshot(conn, out PendingDisconnectedCharacterSave pendingSave)
                && EnqueuePendingDisconnectedCharacterSave(pendingSave))
            {
                disconnectSnapshotOwned = true;
                disconnectCharacterId = pendingSave.CharacterId;
                DrainPendingDisconnectedCharacterSaves();
                while (_isRunning && !IsPendingDisconnectedCharacterSaveDurable(pendingSave))
                {
                    TryPersistPendingDisconnectedCharacterSpool();
                    DrainPendingDisconnectedCharacterSaves();
                    if (!IsPendingDisconnectedCharacterSaveDurable(pendingSave))
                        yield return ServerRuntime.DelaySeconds(1);
                }
            }
            else
            {
                PendingDisconnectCaptureFailure captureFailure = MarkDisconnectCaptureFailure(conn);
                while (!IsFailedDisconnectCaptureFenceDurable(captureFailure))
                {
                    TryPersistPendingDisconnectedCharacterSpool();
                    if (!IsFailedDisconnectCaptureFenceDurable(captureFailure))
                    {
                        if (!_isRunning)
                            yield break;
                        yield return ServerRuntime.DelaySeconds(1);
                    }
                }
            }
            TouchSoloDungeonInstance(conn, "disconnect");
        }

        CancelPendingRoomClientEpoch(conn);
        BlingGnomeRuntime.Instance.OnPlayerDisconnect(conn.ConnId);
        _pendingBlingGnomeSkillEffects.RemoveAll(effect => ReferenceEquals(effect.Owner, conn));

        if (conn.LoginAdmitted && conn.LoginName != null)
            _activeModifiers.Clear(conn.LoginName);

        if (conn.LoginAdmitted && conn.LoginName != null)
            _debuffCooldowns.Remove(conn.LoginName);

        if (conn.LoginAdmitted && conn.LoginName != null)
        {
            _freePlayerModifierComponentIds.Remove(conn.LoginName);
        }

        var group = GroupDirectory.Instance.GetGroupForConn(conn.ConnId);
        if (group != null)
        {
            var groupMember = group.Members.Find(member => member.ConnId == conn.ConnId);
            if (groupMember != null)
            {
                groupMember.CharSqlId = GetCharSqlId(conn);
                groupMember.AvatarEntityId = GetPlayerAvatarId(conn.LoginName);
                if (_selectedCharacter.TryGetValue(conn.LoginName, out var selectedCharacter))
                    groupMember.Name = selectedCharacter.Name ?? groupMember.Name;
            }

            uint disconnectedCharId = GetCharSqlId(conn);

            if (GroupDirectory.Instance.DisconnectMember(conn.ConnId))
            {
                if (group.Members.Any(member => member.IsOnline))
                {
                    byte[] disconnectPacket = GroupPackets.BuildMemberDisconnected(group.GroupId, disconnectedCharId);
                    foreach (var remainingMember in group.Members)
                    {
                        if (!remainingMember.IsOnline) continue;
                        var remainingMemberConnection = FindConnectionById(remainingMember.ConnId);
                        if (remainingMemberConnection != null)
                            SendToClient(remainingMemberConnection, disconnectPacket);
                    }

                    Debug.LogError($"[GROUP] Sent 0x49 for disconnect: {conn.LoginName} charId=0x{disconnectedCharId:X8}");
                }
                else if (conn.ReplacementConnectionId == 0)
                {
                    foreach (var member in group.Members.ToList())
                        GroupDirectory.Instance.LeaveGroup(member.ConnId);
                }
            }
            conn.GroupConnectedSent = false;
        }

        if (conn.IsSpawned)
        {
            BroadcastEntityRemove(conn, conn.CurrentZoneGcType);
            conn.IsSpawned = false;
        }
        _monsterSpawnSentByConn.Remove(conn.ConnId);
        _encounterObjectSentByConn.Remove(conn.ConnId);
        ReassignMonsterOwnership(conn);

        string disconnKey = conn.ConnId.ToString();
        ClearRemoteActionRelayState(conn);
        ClearPvpConnectionRuntime(conn, "disconnect", true);
        ClearUseTarget(conn);
        CancelPendingCombatForConnection(conn);
        ClearActiveSkillCooldownRuntimeForConnection(conn);
        Combat.WeaponUseRuntime.Instance.ClearConnection(disconnKey);
        if (conn.Avatar != null)
            CombatRuntime.Instance.UnregisterPlayer((uint)conn.Avatar.Id);
        else if (_playerAvatarEntityId.TryGetValue(disconnKey, out uint oldAvatarId))
            CombatRuntime.Instance.UnregisterPlayer(oldAvatarId);
        Debug.LogError($"[COMBAT-LIFECYCLE] disconnect cleared combat state conn={conn.ConnId} avatar={(conn.Avatar != null ? conn.Avatar.Id : 0)}");
        _playerAvatarEntityId.Remove(disconnKey);
        _playerNextSkillEntityId.Remove(disconnKey);
        _playerSkillsComponentId.Remove(disconnKey);
        _playerSkillSlots.Remove(disconnKey);
        _encounterObjectSentByConn.Remove(conn.ConnId);
        _monsterSpawnSentByConn.Remove(conn.ConnId);
        CancelTradeOnDisconnect(conn);
        _users.Remove(conn.ConnId);
        _connections.Remove(conn.ConnId);

        if (conn.LoginAdmitted)
        {
            try
            {
                var forfeited = Gameplay.PVPMatchmaking.Instance.HandleDisconnect(conn.LoginName, _combatTick);
                if (forfeited != null) FinalizeMatchResults(forfeited);
            }
            catch (Exception ex) { Debug.LogError($"[PVP] disconnect cleanup: {ex.Message}"); }

            try
            {
                var forfeitedDuel = _duelRuntime.HandleDisconnect(conn.LoginName, _combatTick);
                if (forfeitedDuel != null)
                {
                    string remainingLogin = string.Equals(forfeitedDuel.ChallengerLogin, conn.LoginName, StringComparison.OrdinalIgnoreCase)
                        ? forfeitedDuel.TargetLogin
                        : forfeitedDuel.ChallengerLogin;
                    if (forfeitedDuel.State == Gameplay.DuelRuntime.DuelState.Active)
                    {
                        SendDuelEndPackets(remainingLogin, conn.LoginName, forfeitedDuel);
                    }
                    else
                    {
                        RRConnection remaining = FindConnectionByLogin(remainingLogin);
                        if (remaining != null)
                        {
                            uint disconnectedCharacterId = string.Equals(forfeitedDuel.ChallengerLogin, conn.LoginName, StringComparison.OrdinalIgnoreCase)
                                ? forfeitedDuel.ChallengerCharSqlId
                                : forfeitedDuel.TargetCharSqlId;
                            SendToClient(remaining, PVPPackets.BuildDuelStatus(PVPPackets.DuelStatusType.Cancelled, disconnectedCharacterId, 0, 0));
                        }
                    }
                }
            }
            catch (Exception ex) { Debug.LogError($"[PVP-DUEL] disconnect cleanup: {ex.Message}"); }
        }

        if (conn.LoginAdmitted && conn.LoginName != null && _selectedCharacter.TryGetValue(conn.LoginName, out var disconnChar))
        {
            SocialRuntime.Instance.PlayerOffline(conn.LoginName, disconnChar.Name, SendSocialViaAuth);
            try { PosseRuntime.Instance.NotifyMemberStateChange(disconnChar.Id, this); }
            catch (Exception ex) { Debug.LogError($"[POSSE] disconnect notify failed: {ex.Message}"); }
        }
        else if (conn.LoginAdmitted && conn.LoginName != null)
        {
            SocialRuntime.Instance.ForceRemoveOnline(conn.LoginName);
        }
        if (conn.LoginAdmitted && disconnectSnapshotOwned && disconnectCharacterId != 0)
            InvalidateCharacterRuntimeState(conn, disconnectCharacterId);
        if (conn.LoginAdmitted && conn.ReplacementConnectionId == 0)
            QueueConnection.RemoveQueueStream(conn.LoginName);

        conn.LoginAdmissionPending = false;
        _persistenceSaveSuppressedConnections.Remove(conn.ConnId);
        conn.Disconnect();
    }

    private readonly byte[] _receiveBuffer = new byte[8192];

    private void DrainLiveClientInputBeforeNativeServerTick()
    {
        DrainPendingDisconnectedCharacterSaves();
        DrainPendingInitialLoginAdmissions();
        if (_connections.Count == 0)
            return;

        byte[] buffer = _receiveBuffer;
        foreach (RRConnection conn in GetConnectionInsertionOrderSnapshot())
        {
            if (conn == null || !conn.IsConnected || conn.Client == null || conn.Stream == null)
                continue;
            if (!conn.Client.Connected)
                continue;

            try
            {
                while (!conn.LoginAdmissionPending && conn.Stream.DataAvailable)
                {
                    int bytesRead = conn.Stream.Read(buffer, 0, buffer.Length);
                    if (bytesRead <= 0)
                        break;

                    ProcessReceivedBytes(conn, buffer.AsSpan(0, bytesRead));
                }
            }
            catch (Exception ex)
            {
                Debug.LogError($"[GAME-INPUT] drain conn={conn.ConnId} state=failed message='{ex.Message}'");
            }
        }
    }

    private void ProcessMessage(RRConnection conn, byte[] data)
    {
        ProcessReceivedBytes(conn, data);
    }

    private void ProcessReceivedBytes(RRConnection conn, ReadOnlySpan<byte> data)
    {
        if (conn == null) return;
        var input = conn.InboundGameBytes;
        input.AddRange(data);
        int consumed = 0;
        try
        {
            // A login waiting for its predecessor's save cannot admit later actions,
            // even when a frame is split between multiple socket reads.
            while (!conn.LoginAdmissionPending && consumed < input.Count)
            {
                int length = GameFrameReader.Length(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(input)[consumed..]);
                if (length == 0) break;
                if (length < 0)
                {
                    byte badType = input[consumed++];
                    Debug.LogError($"[GAME-INPUT] Dropped invalid top-level byte 0x{badType:X2}; buffered={input.Count - consumed}");
                    continue;
                }
                var message = new byte[length];
                input.CopyTo(consumed, message, 0, length);
                consumed += length;
                ProcessSingleMessage(conn, message);
            }
        }
        finally
        {
            if (consumed != 0)
                input.RemoveRange(0, consumed);
        }
    }

    private void ProcessBufferedMessageBlock(RRConnection conn, byte[] data)
    {
        int offset = 0;

        while (offset < data.Length)
        {
            if (data.Length - offset < 1) break;

            byte messageType = data[offset];
            int messageLen = CalculateMessageLength(data, offset, messageType);

            if (messageLen <= 0 || offset + messageLen > data.Length)
            {
                Debug.LogError($"[MSG-LOOP] Invalid message length {messageLen} at offset {offset}, remaining {data.Length - offset}");
                break;
            }

            byte[] singleMessage = new byte[messageLen];
            Array.Copy(data, offset, singleMessage, 0, messageLen);

            ProcessSingleMessage(conn, singleMessage);

            offset += messageLen;
        }
    }

    private int CalculateMessageLength(byte[] data, int offset, byte messageType)
    {
        switch (messageType)
        {
            case 0x02:
                return 1;
            case 0x03:
                return 4;
            case 0x0A:
                if (data.Length - offset < 8) return -1;
                uint bodyLen = BitConverter.ToUInt32(data, offset + 4);
                return 8 + (int)bodyLen;
            case 0x0E:
                if (data.Length - offset < 8) return -1;
                uint eBodyLen = (uint)(data[offset + 4] | (data[offset + 5] << 8) | (data[offset + 6] << 16));
                return 8 + (int)eBodyLen;
            case 0x10:
                if (data.Length - offset < 8) return -1;
                uint directBodyLen = (uint)(data[offset + 4] | (data[offset + 5] << 8) | (data[offset + 6] << 16));
                return 8 + (int)directBodyLen;
            default:
                return 1;
        }
    }
}
