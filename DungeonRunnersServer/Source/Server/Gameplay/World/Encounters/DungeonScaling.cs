using System;
using System.Collections.Generic;
using DungeonRunners.Data;

namespace DungeonRunners.Gameplay;

// Zone bounds and runtime levels are one-based. Only saved characters use a zero-based level.
internal readonly record struct DungeonScaling(byte Level, byte Minimum, byte Maximum)
{
    internal static DungeonScaling? Resolve(string zone, int entrantLevel)
    {
        if (string.IsNullOrEmpty(zone) || !GCDatabase.Instance.IsLoaded) return null;
        var definition = GCDatabase.Instance.Resolve("zone." + zone);
        int min = definition?.GetInt("MinLevel", 0) ?? 0;
        int max = definition?.GetInt("MaxLevel", 0) ?? 0;
        if (min < 1 || max < min || max > 110) return null;
        return new((byte)Math.Clamp(entrantLevel, min, max), (byte)min, (byte)max);
    }

    internal static string Family(string zone)
    {
        int split = zone.IndexOf('_');
        return split > 0 ? zone[..split] : zone;
    }

    internal byte MonsterLevel(int offset) =>
        (byte)Math.Clamp((long)Level + offset, Minimum, Maximum);
}

public partial class ZoneSpawner
{
    private readonly Dictionary<string, DungeonScaling> _scaling = new(StringComparer.OrdinalIgnoreCase);

    internal DungeonScaling? ScalingFor(string key)
    {
        lock (_proceduralPreparationLock)
            return key != null && _scaling.TryGetValue(key, out var scale) ? scale : null;
    }

    internal DungeonScaling FreezeScaling(string key, DungeonScaling scale)
    {
        lock (_proceduralPreparationLock)
        {
            _scaling.TryAdd(key, scale);
            return _scaling[key];
        }
    }
}
