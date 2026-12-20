namespace DungeonRunners.Combat;

// HP and mana share the unit update. Only explicit room and spawn boundaries can re-anchor it.
internal struct UnitRegenClock
{
    private uint? _last;
    public readonly bool IsInitialized => _last.HasValue;

    public void Anchor(uint tick) => _last = tick;

    // The snapshot includes the current cooldowns. Only the first live update
    // is due, even if the room was empty for many simulation ticks.
    public void ResumeAt(uint tick)
    {
        if (tick > 0 && _last is uint previous && previous < tick)
            _last = tick - 1;
    }

    public bool TryAdvance(uint tick, out int elapsed, bool includeFirstTick = false)
    {
        if (_last is uint previous)
        {
            elapsed = HealthWire.Elapsed(previous, tick);
            if (elapsed == 0) return false;
        }
        else
        {
            elapsed = includeFirstTick && tick > 0 ? 1 : 0;
        }

        _last = tick;
        return true;
    }
}
