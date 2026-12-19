using System;
using System.Collections.Generic;
using DungeonRunners.Data;
using DungeonRunners.Utilities;

namespace DungeonRunners.Combat;

// Fixed, horizontal, self-centered bursts. SpellBurstEffect::doEffect spaces
// directions across both arc endpoints and doBurst visits each child in order.
internal sealed class MonsterSpawnBurst(int count, int arc, int distance, string[] units)
{
    internal static bool TryRead(GCNode node, out MonsterSpawnBurst result, out string reason)
    {
        result = null;
        reason = "unsupported-spawn-burst-geometry";
        int count = node.GetInt("BurstCountMin", 1);
        int arc = node.GetInt("ArcMin", 0);
        int distance = node.GetInt("BurstDistance", 0);
        if (count < 2 || count > 255 || node.GetInt("BurstCountMax", count) != count
            || arc < 0 || arc > 360 || node.GetInt("ArcMax", arc) != arc
            || distance <= 0 || distance > 255 || node.GetInt("BurstOffset", 0) != distance)
            return false;

        var units = new List<string>();
        reason = "unsupported-spawn-burst-child";
        foreach (var child in node.EnumerateChildrenInOrder())
        {
            if (!string.Equals(child.Extends, "SpellSpawnEffect", StringComparison.OrdinalIgnoreCase)
                || child.GetInt("LevelOffset", 0) != 0 || child.GetFixed32("Chance", 100 << 8) != 100 << 8)
                return false;
            string path = child.GetString("SpawnUnit", null);
            if (string.IsNullOrWhiteSpace(path) || GCDatabase.Instance.ResolveWithInheritance(path) == null)
                return false;
            units.Add(path);
        }
        if (units.Count == 0) return false;
        result = new MonsterSpawnBurst(count, arc, distance, units.ToArray());
        reason = null;
        return true;
    }

    internal bool Execute(CombatRuntime runtime, Monster source, (int X, int Y, int Z) center)
    {
        int step = arc / (count - 1);
        bool complete = true;
        for (int i = 0; i < count; i++)
        {
            int degrees = (360 - arc / 2 + i * step) % 360;
            var direction = VectorType2D.FromHeading(new Fixed32(degrees << 8));
            int x = center.X + direction.X.RawValue * distance;
            int y = center.Y + direction.Y.RawValue * distance;
            foreach (string unit in units)
            {
                var spawned = runtime.SpawnMonsterFixed(unit, x, y, center.Z, source.HeadingFixed,
                    source.ZoneName, encounterDifficultyF32: source.DifficultyF32, instanceKey: source.InstanceKey);
                complete &= spawned != null;
            }
        }
        return complete;
    }
}
