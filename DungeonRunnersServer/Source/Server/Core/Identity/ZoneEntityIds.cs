using System;
using System.Collections.Generic;

namespace DungeonRunners.Core
{
    // The allocator serializes reservations and zone changes under the same lock.
    // Keep the last outgoing zone reserved while its replacement is being populated.
    internal sealed class ZoneEntityIds
    {
        private List<ushort> _current = new();
        private List<ushort> _previous = new();
        private bool _closed;

        internal List<ushort> Current
        {
            get
            {
                ThrowIfClosed();
                return _current;
            }
        }

        internal void ThrowIfClosed() => ObjectDisposedException.ThrowIf(_closed, this);

        internal void Advance()
        {
            NetworkEntityIdRegistry.ReleaseBatch(NetworkEntityIdDomain.General, _previous);
            _previous.Clear();
            (_current, _previous) = (_previous, _current);
        }

        internal void Close()
        {
            if (_closed) return;
            _closed = true;
            NetworkEntityIdRegistry.ReleaseBatch(NetworkEntityIdDomain.General, _current);
            NetworkEntityIdRegistry.ReleaseBatch(NetworkEntityIdDomain.General, _previous);
            _current.Clear();
            _previous.Clear();
        }
    }
}
