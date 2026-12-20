using System.Buffers.Binary;
using DungeonRunners.Core;

internal static class LoginHandoffTests
{
    private sealed class Clock : TimeProvider
    {
        public long Now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Now;
    }

    private static byte[] Frame(uint ticket, uint user = 0)
    {
        byte[] frame = [9, 0, 0, 0, 7, 0, 0, 0, 0, 0, 0, 0, 0];
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(5), user);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(9), ticket);
        return frame;
    }

    public static void SharedAddress()
    {
        var registry = new LoginHandoffs(new Clock());
        var players = Enumerable.Range(0, 4)
            .Select(i => new LoginHandoffs.Player($"demo{i}", "127.0.0.1")).ToArray();
        var queue = players.Select(registry.IssueQueue).ToArray();
        var game = new uint[4];
        foreach (int i in new[] { 3, 0, 2, 1 })
        {
            var message = Frame(queue[i], queue[(i + 1) % 4]);
            if (registry.TryEnterGame(queue[i], i, out _) ||
                registry.TryJoinQueue(message.AsSpan(0, 12), out _) ||
                registry.TryJoinQueue(Frame(0, queue[i]), out _) ||
                !registry.TryJoinQueue(message, out var player) || player != players[i] ||
                registry.TryJoinQueue(message, out _) || !registry.TryReserveGame(player, 4, out game[i]))
                throw new InvalidOperationException("Queue handoff did not preserve the requesting player");
        }
        foreach (int i in new[] { 1, 0, 3, 2 })
        {
            byte[] frame = LoginHandoffs.EncodeGameHandoff(0x0100007f, 2604, game[i]);
            uint response = BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(17));
            if (frame.Length != 21 || frame[0] != 17 || frame[4] != 14 ||
                BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(13)) != 0 ||
                registry.TryJoinQueue(Frame(game[i]), out _) ||
                !registry.TryEnterGame(response, 100 + i, out var login) || login != players[i].Login ||
                registry.TryEnterGame(game[i], 200 + i, out _) || registry.Occupied != 4)
                throw new InvalidOperationException("Game admission changed account or consumed another slot");
        }
        registry.LeaveGame(99);
        registry.LeaveGame(101);
        registry.LeaveGame(101);
        if (registry.Occupied != 3) throw new InvalidOperationException("Unexpected disconnect released another slot");
    }

    public static void StaleReservation()
    {
        var clock = new Clock();
        var registry = new LoginHandoffs(clock);
        var player = new LoginHandoffs.Player("demo", "127.0.0.1");
        var queue = registry.IssueQueue(player);
        if (!registry.TryReserveGame(player, 1, out uint stale) || registry.TryReserveGame(player, 1, out _))
            throw new InvalidOperationException("Invalid queue capacity");
        clock.Now = LoginHandoffs.Lifetime.Ticks;
        if (registry.TryJoinQueue(Frame(queue), out _) || registry.TryEnterGame(stale, 1, out _) ||
            !registry.TryReserveGame(player, 1, out uint live) || !registry.TryEnterGame(live, 1, out _))
            throw new InvalidOperationException("Abandoned reservation survived timeout");
        clock.Now *= 3;
        if (registry.Occupied != 1) throw new InvalidOperationException("Active connection expired");
        registry.Clear();
        if (registry.Occupied != 0) throw new InvalidOperationException("Stale capacity after shutdown");
    }
}
