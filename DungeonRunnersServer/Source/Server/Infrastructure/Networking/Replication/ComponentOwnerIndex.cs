using System.Collections.Generic;

namespace DungeonRunners.Networking.EntitySynchInfo;

internal sealed class ComponentOwnerIndex
{
    internal readonly record struct Binding(uint EntityId, EntitySynchInfoOwnerKind Kind);

    private readonly Dictionary<ushort, Binding> _bindings = new();
    private readonly Dictionary<uint, List<ushort>> _byOwner = new();

    internal bool TryGet(ushort component, out Binding binding) => _bindings.TryGetValue(component, out binding);

    internal void Register(ushort component, uint entity, EntitySynchInfoOwnerKind kind)
    {
        if (component == 0 || entity == 0) return;
        var binding = new Binding(entity, kind);
        if (_bindings.TryGetValue(component, out var previous))
        {
            if (previous == binding) return;
            var ids = _byOwner[previous.EntityId];
            ids.Remove(component);
            if (ids.Count == 0) _byOwner.Remove(previous.EntityId);
        }

        if (!_byOwner.TryGetValue(entity, out var components))
            _byOwner.Add(entity, components = new List<ushort>(6));
        components.Add(component);
        _bindings[component] = binding;
    }

    // Components may have been reassigned before their former owner disconnects.
    internal void RemoveOwner(uint entity)
    {
        if (!_byOwner.Remove(entity, out var components)) return;
        foreach (ushort id in components) _bindings.Remove(id);
    }
}
