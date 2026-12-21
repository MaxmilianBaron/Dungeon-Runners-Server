using System.Collections.Generic;

namespace DungeonRunners.Combat;

internal enum ModifierKind { Monster, PlayerDamage, Aura }

internal struct ModifierSchedule
{
    private (long Order, ModifierKind Kind, string Key) _first;
    private List<(long Order, ModifierKind Kind, string Key)> _multiple;
    public int Count { get; private set; }

    public readonly (long Order, ModifierKind Kind, string Key) this[int index] =>
        _multiple == null ? _first : _multiple[index];

    public void Add(long order, ModifierKind kind, string key)
    {
        if (Count == 0)
            _first = (order, kind, key);
        else
        {
            _multiple ??= [_first];
            int index = Count;
            while (index > 0 && _multiple[index - 1].Order > order)
                index--;
            _multiple.Insert(index, (order, kind, key));
        }
        Count++;
    }
}
