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
    private void ProcessSingleMessage(RRConnection conn, byte[] data)
    {
        WirePacketTally.OnRawTCP(data);
        if (data.Length < 1) return;

        byte messageType = data[0];

        switch (messageType)
        {
            case 0x02:
                HandlePing(conn, data);
                break;
            case 0x03:
                HandleConnect(conn, data);
                break;
            case 0x0A:
                HandleCompressedA(conn, data);
                break;
            case 0x0E:
                HandleCompressedE(conn, data);
                break;
            case 0x10:
                HandleDirectMessage(conn, data);
                break;
            default:
                Debug.LogError($"[RAW-IN] UNKNOWN message type: 0x{messageType:X2}");
                break;
        }
    }

    private void HandlePing(RRConnection conn, byte[] data)
    {
        var writer = new LEWriter();
        writer.WriteByte(0x02);
        if (data.Length > 1)
        {
            byte[] pingData = new byte[data.Length - 1];
            Array.Copy(data, 1, pingData, 0, data.Length - 1);
            writer.WriteBytes(pingData);
        }
        byte[] response = writer.ToArray();
        lock (conn.SendLock)
        {
            conn.Stream.Write(response, 0, response.Length);
        }
    }

    private void HandleConnect(RRConnection conn, byte[] data)
    {
        Debug.Log($"Client {conn.ConnId} sent connect message");

        var reader = new LEReader(data);
        reader.ReadByte();
        uint clientId = reader.ReadUInt24();
        _peerId24[conn.ConnId] = clientId;

        Debug.Log($"[CLIENT] peerId=0x{clientId:X6}");

        var writer = new LEWriter();
        writer.WriteByte(0x04);
        writer.WriteUInt24((int)clientId);
        writer.WriteUInt32(0);

        byte[] response = writer.ToArray();
        lock (conn.SendLock)
        {
            conn.Stream.Write(response, 0, response.Length);
        }
        Debug.Log($"Sent connect response to client {conn.ConnId}");
    }

    private void HandleCompressedA(RRConnection conn, byte[] data)
    {
        try
        {
            var reader = new LEReader(data);
            reader.ReadByte();
            uint peerId = reader.ReadUInt24();
            uint bodyLen = reader.ReadUInt32();
            byte channel = reader.ReadByte();
            byte messageType = reader.ReadByte();
            reader.ReadByte();
            uint uncompressedLen = reader.ReadUInt32();

            byte[] compressed = reader.ReadBytes((int)(bodyLen - 7));
            byte[] payload = ZlibUtil.Inflate(compressed);

            HandleChannelMessage(conn, channel, messageType, payload);
        }
        catch (Exception ex)
        {
            Debug.LogError($"[GAME-SERVER] handleCompressedA state=failed message='{ex.Message}'");
        }
    }

    private void HandleCompressedE(RRConnection conn, byte[] data)
    {
        try
        {
            var reader = new LEReader(data);
            reader.ReadByte();
            uint dest = reader.ReadUInt24();
            uint bodyLen = reader.ReadUInt24();
            reader.ReadByte();
            uint source = reader.ReadUInt24();
            reader.ReadBytes(5);
            uint uncompressedLen = reader.ReadUInt32();

            byte[] compressed = reader.ReadBytes((int)(bodyLen - 12));

            byte[] payload = ZlibUtil.Inflate(compressed);

            if (payload.Length >= 2)
            {
                byte channel = payload[0];
                byte messageType = payload[1];
                byte[] innerData = new byte[payload.Length - 2];
                Array.Copy(payload, 2, innerData, 0, innerData.Length);

                HandleChannelMessage(conn, channel, messageType, innerData);
            }
            else
            {
                Debug.LogError($"[E-LANE] Payload too short: {payload.Length} bytes");
            }
        }
        catch (Exception ex)
        {
            Debug.LogError($"[E-LANE] state=failed message='{ex.Message}'");
        }
    }

    private void HandleDirectMessage(RRConnection conn, byte[] data)
    {
        try
        {
            var reader = new LEReader(data);
            reader.ReadByte();
            uint peerId = reader.ReadUInt24();
            uint bodyLen = reader.ReadUInt24();
            byte channel = reader.ReadByte();
            byte[] payload = reader.ReadBytes((int)bodyLen);

            Debug.Log($"Direct message: peer=0x{peerId:X6}, channel={channel}");
            HandleChannelMessage(conn, channel, 0, payload);
        }
        catch (Exception ex)
        {
            Debug.LogError($"[GAME-SERVER] handleDirectMessage state=failed message='{ex.Message}'");
        }
    }

    private void HandleChannelMessage(RRConnection conn, byte channel, byte messageType, byte[] data)
    {
        WirePacketTally.OnChannel(channel, messageType, data);
        if (channel != 0 && (conn == null || !conn.LoginAdmitted || conn.LoginAdmissionPending))
        {
            Debug.LogError($"[LOGIN] state=rejected phase=pre-admission-channel conn={conn?.ConnId ?? 0} channel={channel} type={messageType}");
            conn?.Disconnect();
            return;
        }

        switch (channel)
        {
            case 0:
                HandleInitialConnection(conn, messageType, data);
                break;
            case 3:
                SocialRuntime.Instance.HandleMessage(conn, messageType, data, SendSocialViaAuth);
                break;
            case 4:
                HandleCharacterChannel(conn, messageType, data);
                break;
            case 6:
                Debug.LogError($"[CHAT-CH6] type=0x{messageType:X2} len={data?.Length ?? 0} hex={(data != null && data.Length > 0 ? BitConverter.ToString(data, 0, Math.Min(data.Length, 48)) : "")}");
                if (_adminCommands == null)
                {
                    _adminCommands = new AdminCommands();
                    _adminCommands.SetServerCallbacks(
                        (connection, zone) => ChatChangeZone(connection, zone),
                        (connection) => GetActiveCharacter(connection)?.DeepClone(),
                        (connection, character, reason) => TrySaveCharacterForConn(connection, character, reason),
                        HandleAdminLevelUp,
                        (login, gcType, modId) => _activeModifiers.AddOrReplace(login, new ActiveModifier
                        {
                            GCType = gcType,
                            Id = modId,
                            Level = 0,
                            PowerLevel = 0,
                            Duration = 0,
                            SourceIsSelf = 0,
                            AddedSimulationTick = _combatTick
                        }),
                        (login, modId) => _activeModifiers.RemoveById(login, modId),
                        AdminCompleteQuest,
                        (c, w) => { WritePlayerEntitySynch(c, w); }
                    );
                }
                {
                    PlayerState adminPs = GetPlayerState(conn.ConnId.ToString());
                    if (IsPlayerAdmin(conn.LoginName) && _adminCommands.TryExecute(conn, messageType, data, adminPs, SendSystemMessage, SendToClient))
                        break;
                }
                {
                    bool handledByGnome = false;
                    try
                    {
                        var peekReader = new LEReader(data);
                        string peekMessage = peekReader.ReadCString();
                        if (peekMessage.StartsWith("@"))
                        {
                            string command = peekMessage.Substring(1).Trim().ToLower();
                            if (command == "gnome" || command == "bling" || command == "blinggnome" || command == "gs" || command == "gnomestatus")
                            {
                                BlingGnomeRuntime.Instance.SetServer(this);
                                BlingGnomeRuntime.Instance.TryExecute(conn, data, SendCompressedA, SendSystemMessage);
                                handledByGnome = true;
                            }
                        }
                    }
                    catch { }
                    if (handledByGnome) break;
                }
                if (_chatCommands == null) _chatCommands = new ChatCommands(this);
                if (!_chatCommands.TryExecute(conn, data, SendSystemMessage))
                {
                }
                {
                    try
                    {
                        var chatReader = new LEReader(data);
                        string chatText = chatReader.ReadCString();
                        if (!string.IsNullOrEmpty(chatText) && !chatText.StartsWith("/") && !chatText.StartsWith("@"))
                        {
                            HandleChatMessage(conn, messageType, chatText);
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.LogError($"[CHAT-RELAY] state=failed message='{ex.Message}'");
                    }
                }
                break;
            case 7:
                HandleClientEntityChannel(conn, messageType, data);
                break;
            case 9:
                HandleGroupChannel(conn, messageType, data);
                break;
            case 10:
                HandleTradeChannel(conn, messageType, data);
                break;
            case 12:
                SocialRuntime.Instance.HandleMessage(conn, messageType, data, SendSocialViaAuth);
                break;
            case 13:
                Debug.LogError($"[CH13]  type=0x{messageType:X2} dataLen={data?.Length ?? 0} hex={(data != null && data.Length > 0 ? BitConverter.ToString(data, 0, Math.Min(30, data.Length)) : "EMPTY")} ");
                if (messageType == 0x07)
                {
                    Debug.LogError($"[CH13] -> Routing to goToCheckpoint (0x07)");
                    HandleCheckpointTeleportRequest(conn, data);
                }
                else if (messageType == 0x08)
                {
                    if (data is { Length: 1 } && data[0] == 1 && conn.TickUpdatesActive && conn.AllowFlush && !conn.PortalClientEntityEpochClosing)
                        HandleClientRequestRespawn(conn, zoneErrorTransfer: true);
                }
                else if (messageType == 0x0C)
                {
                    Debug.LogError($"[CH13] -> Routing to Obelisk (0x0C)");
                    HandleObeliskTeleport(conn);
                }
                else if (messageType == 0x0B)
                {
                    Debug.LogError($"[CH13] -> Routing to SavedPlace (0x0B)");
                    HandleSavedPlaceTeleport(conn);
                }
                else
                {
                    Debug.LogError($"[CH13] -> UNHANDLED type 0x{messageType:X2} - routing to HandleZoneChannel");
                    HandleZoneChannel(conn, data);
                }
                break;
            case 11:
                HandleGroupClientChannel(conn, messageType, data);
                break;
            case 15:
                PosseRuntime.Instance.HandleMessage(conn, messageType, data, SendSocialViaAuth, this);
                break;
            default:
                {
                    string hex = (data != null && data.Length > 0)
                        ? BitConverter.ToString(data, 0, Math.Min(48, data.Length))
                        : "EMPTY";
                    Debug.LogError($"[POSSE] unhandled channel={channel} type=0x{messageType:X2} dataLen={data?.Length ?? 0} hex={hex}");
                }
                break;
        }
    }
}
