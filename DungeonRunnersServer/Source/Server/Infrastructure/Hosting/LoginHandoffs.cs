using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading;

namespace DungeonRunners.Core;

// Each leg of the login protocol has its own one-use ticket. Multiple clients
// may share a network address and may finish the two legs in different orders.
internal sealed class LoginHandoffs(TimeProvider clock)
{
    internal readonly record struct Player(string Login, string ServerAddress);
    private readonly record struct Ticket(Player Player, bool Game, long IssuedAt);
    internal static LoginHandoffs Shared { get; } = new(TimeProvider.System);
    internal static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);

    private readonly Lock _gate = new();
    private readonly Dictionary<uint, Ticket> _pending = [];
    private readonly Queue<(uint Id, long IssuedAt)> _expiry = new();
    private readonly HashSet<int> _connected = [];
    private int _reserved;

    internal int Occupied
    {
        get
        {
            lock (_gate)
            {
                Expire();
                return _reserved + _connected.Count;
            }
        }
    }

    internal uint IssueQueue(Player player)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(player.Login);
        lock (_gate)
        {
            Expire();
            return Issue(player, false);
        }
    }

    internal const int QueueLoginLength = 13;

    internal static byte[] EncodeGameHandoff(uint address, uint port, uint gameTicket)
    {
        var frame = new byte[21];
        BinaryPrimitives.WriteUInt32LittleEndian(frame, 17);
        frame[4] = 0x0E;
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(5), address);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(9), port);
        // The last word, following the reserved user field, is returned on channel zero.
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(17), gameTicket);
        return frame;
    }

    internal bool TryJoinQueue(ReadOnlySpan<byte> frame, out Player player)
    {
        player = default;
        if (frame.Length != QueueLoginLength || BinaryPrimitives.ReadUInt32LittleEndian(frame) != QueueLoginLength - 4 ||
            frame[4] != 0x07) return false;
        // The client sends the user field first and the handoff ticket last.
        uint id = BinaryPrimitives.ReadUInt32LittleEndian(frame[9..]);
        lock (_gate) return Take(id, false, out player);
    }

    internal bool TryReserveGame(Player player, int capacity, out uint id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(player.Login);
        lock (_gate)
        {
            Expire();
            id = 0;
            if (_reserved + _connected.Count >= capacity) return false;
            id = Issue(player, true);
            _reserved++;
            return true;
        }
    }

    internal bool TryEnterGame(uint id, int connectionId, out string login)
    {
        lock (_gate)
        {
            login = null;
            if (_connected.Contains(connectionId) || !Take(id, true, out var player)) return false;
            _connected.Add(connectionId);
            login = player.Login;
            return true;
        }
    }

    internal void LeaveGame(int connectionId)
    {
        lock (_gate) _connected.Remove(connectionId);
    }

    internal void Clear()
    {
        lock (_gate)
        {
            _pending.Clear();
            _expiry.Clear();
            _connected.Clear();
            _reserved = 0;
        }
    }

    private uint Issue(Player player, bool game)
    {
        Span<byte> bytes = stackalloc byte[sizeof(uint)];
        var ticket = new Ticket(player, game, clock.GetTimestamp());
        uint id;
        do
        {
            RandomNumberGenerator.Fill(bytes);
            id = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        } while (id == 0 || !_pending.TryAdd(id, ticket));
        _expiry.Enqueue((id, ticket.IssuedAt));
        return id;
    }

    private bool Take(uint id, bool game, out Player player)
    {
        Expire();
        player = default;
        if (!_pending.TryGetValue(id, out var ticket) || ticket.Game != game) return false;
        _pending.Remove(id);
        if (game) _reserved--;
        player = ticket.Player;
        return true;
    }

    private void Expire()
    {
        long now = clock.GetTimestamp();
        while (_expiry.TryPeek(out var entry))
        {
            if (_pending.TryGetValue(entry.Id, out var ticket) && ticket.IssuedAt == entry.IssuedAt)
            {
                if (clock.GetElapsedTime(ticket.IssuedAt, now) < Lifetime) break;
                _pending.Remove(entry.Id);
                if (ticket.Game) _reserved--;
            }
            _expiry.Dequeue();
        }
    }
}
