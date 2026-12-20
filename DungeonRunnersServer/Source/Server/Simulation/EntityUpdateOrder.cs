using System;
using System.Collections.Generic;

namespace DungeonRunners.Combat
{
    // Owns the client-visible order and tick bounds without depending on entity types.
    internal sealed class EntityUpdateOrder
    {
        private readonly List<uint> _entities = new List<uint>();
        private readonly Dictionary<uint, uint> _admissionTicks = new Dictionary<uint, uint>();
        private readonly Dictionary<uint, uint> _removalTicks = new Dictionary<uint, uint>();
        private readonly List<uint> _removalOrder = new List<uint>();

        public void Register(uint entityId, uint admissionTick)
        {
            if (entityId == 0)
                return;

            if (_admissionTicks.TryAdd(entityId, admissionTick))
                _entities.Add(entityId);
            else if (admissionTick < _admissionTicks[entityId])
                _admissionTicks[entityId] = admissionTick;
        }

        public void Remove(uint entityId)
        {
            if (!_admissionTicks.Remove(entityId))
                return;

            _entities.Remove(entityId);
            CancelRemoval(entityId);
        }

        public void ScheduleRemoval(uint entityId, uint removalTick)
        {
            if (!_admissionTicks.ContainsKey(entityId))
                return;

            if (_removalTicks.TryAdd(entityId, removalTick))
                _removalOrder.Add(entityId);
            else if (removalTick < _removalTicks[entityId])
                _removalTicks[entityId] = removalTick;
        }

        public void CancelRemoval(uint entityId)
        {
            if (_removalTicks.Remove(entityId))
                _removalOrder.Remove(entityId);
        }

        public void MoveBeforeFirst(uint entityId, Predicate<uint> matches)
        {
            int currentIndex = _entities.IndexOf(entityId);
            for (int i = 0; i < currentIndex; i++)
            {
                if (!matches(_entities[i]))
                    continue;

                _entities.RemoveAt(currentIndex);
                _entities.Insert(i, entityId);
                return;
            }
        }

        public List<uint>.Enumerator GetEnumerator()
        {
            return _entities.GetEnumerator();
        }

        public List<uint> Snapshot()
        {
            return new List<uint>(_entities);
        }

        public List<uint> SnapshotAtTick(uint tick)
        {
            var result = new List<uint>(_entities.Count);
            foreach (uint entityId in _entities)
            {
                if (tick >= _admissionTicks[entityId]
                    && (!_removalTicks.TryGetValue(entityId, out uint removalTick) || tick < removalTick))
                    result.Add(entityId);
            }
            return result;
        }

        public IReadOnlyList<uint> GetDueRemovals(uint tick)
        {
            if (_removalOrder.Count == 0)
                return Array.Empty<uint>();

            var due = new List<uint>();
            foreach (uint entityId in _removalOrder)
                if (tick >= _removalTicks[entityId])
                    due.Add(entityId);
            return due;
        }

        public void Clear()
        {
            _entities.Clear();
            _admissionTicks.Clear();
            _removalTicks.Clear();
            _removalOrder.Clear();
        }
    }
}
