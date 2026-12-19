using System;
using System.Collections.Generic;
using System.Linq;

namespace DungeonRunners.Gameplay;

// This registry owns room identity and inactivity. The server owns world cleanup.
internal sealed class SoloDungeonRegistry
{
    internal const uint RetentionTicks = 18000;
    private readonly record struct Room(uint Id, uint LastActivity);
    private readonly Dictionary<string, Room> _rooms = new(StringComparer.OrdinalIgnoreCase);
    private uint _nextId = 0x80000000u;

    internal int Count => _rooms.Count;

    internal uint Create(string key, uint tick)
    {
        _nextId = _nextId == uint.MaxValue ? 0x80000001u : _nextId + 1;
        _rooms.Add(key, new Room(_nextId, tick));
        return _nextId;
    }

    internal bool TryGet(string key, out uint id)
    {
        bool found = _rooms.TryGetValue(key, out var room);
        id = room.Id;
        return found;
    }

    internal bool IsExpired(string key, uint tick) =>
        _rooms.TryGetValue(key, out var room) && unchecked(tick - room.LastActivity) > RetentionTicks;

    internal bool Touch(string key, uint tick)
    {
        if (!_rooms.TryGetValue(key, out var room)) return false;
        _rooms[key] = room with { LastActivity = tick };
        return true;
    }

    internal void Remove(string key) => _rooms.Remove(key);

    internal string[] SnapshotKeys(string ownerPrefix) =>
        _rooms.Keys.Where(k => k.StartsWith(ownerPrefix, StringComparison.OrdinalIgnoreCase)).ToArray();
}
