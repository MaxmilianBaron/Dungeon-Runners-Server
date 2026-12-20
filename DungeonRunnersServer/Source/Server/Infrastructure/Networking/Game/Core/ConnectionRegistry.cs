using System;
using System.Collections.Generic;

namespace DungeonRunners.Networking;

// The simulation thread owns membership. Snapshots survive removal during a broadcast.
// Connection ids are assigned in accept order and never reused within a server run.
internal sealed class ConnectionRegistry
{
    private readonly Dictionary<int, RRConnection> _byId = new();
    private volatile RRConnection[] _ordered = [];

    public IReadOnlyDictionary<int, RRConnection> ById => _byId;
    public int Count => _byId.Count;
    public bool TryGetValue(int id, out RRConnection connection) => _byId.TryGetValue(id, out connection);
    public RRConnection GetValueOrDefault(int id) => _byId.GetValueOrDefault(id);

    public void Add(RRConnection connection)
    {
        _byId.Add(connection.ConnId, connection);
        PublishSnapshot();
    }

    public void Remove(int id)
    {
        if (_byId.Remove(id))
            PublishSnapshot();
    }

    public void Clear()
    {
        _byId.Clear();
        _ordered = [];
    }

    // Talkback also reads this snapshot. Only the simulation thread touches the dictionary.
    public RRConnection[] Snapshot() => _ordered;

    public uint SpawnedAvatarId(string loginName)
    {
        if (string.IsNullOrEmpty(loginName)) return 0;
        foreach (var connection in Snapshot())
        {
            if (connection.LoginName != loginName) continue;
            uint id = connection.SpawnedAvatarId;
            if (id != 0) return id;
        }
        return 0;
    }

    private void PublishSnapshot()
    {
        var active = new RRConnection[Count];
        _byId.Values.CopyTo(active, 0);
        Array.Sort(active, static (a, b) => a.ConnId.CompareTo(b.ConnId));
        _ordered = active;
    }
}
