using System;
using System.Collections.Generic;

namespace DungeonRunners.Combat
{
    public enum ClientSubEntityKind : byte
    {
        PlayerWeaponProjectile = 1,
        PlayerSpellProjectile = 2,
        MonsterProjectile = 3,
        PlayerSpellChainProjectile = 4,
        MonsterSpellChainProjectile = 5,
        PlayerPvpWeaponProjectile = 6
    }

    public readonly struct ClientSubEntityEntry
    {
        public readonly long Order;
        public readonly ClientSubEntityKind Kind;
        public readonly long LocalId;
        public readonly string InstanceKey;
        private readonly Action<long> _removeRuntime;

        public ClientSubEntityEntry(long order, ClientSubEntityKind kind, long localId, string instanceKey, Action<long> removeRuntime)
        {
            Order = order;
            Kind = kind;
            LocalId = localId;
            InstanceKey = instanceKey;
            _removeRuntime = removeRuntime;
        }

        public void RemoveRuntime()
        {
            _removeRuntime(LocalId);
        }
    }

    internal sealed class ClientSubEntityOrder
    {
        private readonly List<ClientSubEntityEntry> _entries = new List<ClientSubEntityEntry>();
        private long _nextOrder;

        public long Register(ClientSubEntityKind kind, long localId, string instanceKey, Action<long> removeRuntime)
        {
            if (localId <= 0)
                return 0;
            ArgumentNullException.ThrowIfNull(removeRuntime);

            string key = RoomRuntime.NormalizeInstanceKey(instanceKey);
            int index = _entries.FindIndex(entry => Matches(entry, kind, localId, key));
            if (index >= 0)
                return _entries[index].Order;

            long order = ++_nextOrder;
            _entries.Insert(0, new ClientSubEntityEntry(order, kind, localId, key, removeRuntime));
            return order;
        }

        public void Remove(ClientSubEntityKind kind, long localId, string instanceKey)
        {
            string key = RoomRuntime.NormalizeInstanceKey(instanceKey);
            _entries.RemoveAll(entry => Matches(entry, kind, localId, key));
        }

        public List<ClientSubEntityEntry>.Enumerator GetEnumerator()
        {
            return _entries.GetEnumerator();
        }

        public List<ClientSubEntityEntry> Snapshot()
        {
            return new List<ClientSubEntityEntry>(_entries);
        }

        public int RemoveForInstance(string instanceKey)
        {
            return RemoveRuntimeEntries(RoomRuntime.NormalizeInstanceKey(instanceKey));
        }

        public void RemoveAll()
        {
            RemoveRuntimeEntries(null);
        }

        public void Reset()
        {
            _entries.Clear();
            _nextOrder = 0;
        }

        private int RemoveRuntimeEntries(string instanceKey)
        {
            // Runtime removal can unregister entries. Iterate over a stable snapshot.
            int removed = 0;
            foreach (var entry in Snapshot())
            {
                if (instanceKey != null && !string.Equals(entry.InstanceKey, instanceKey, StringComparison.OrdinalIgnoreCase))
                    continue;

                entry.RemoveRuntime();
                Remove(entry.Kind, entry.LocalId, entry.InstanceKey);
                removed++;
            }
            return removed;
        }

        private static bool Matches(ClientSubEntityEntry entry, ClientSubEntityKind kind, long localId, string key)
        {
            return entry.Kind == kind
                && entry.LocalId == localId
                && string.Equals(entry.InstanceKey, key, StringComparison.OrdinalIgnoreCase);
        }
    }
}
