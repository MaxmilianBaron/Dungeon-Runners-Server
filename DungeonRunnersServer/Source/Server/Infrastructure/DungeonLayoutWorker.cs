using System.Collections.Generic;
using System.Threading.Tasks;

namespace DungeonRunners.Gameplay;

// Only immutable inputs cross into the worker. ZoneSpawner checks the
// instance, seed and invalidation on the simulation thread before committing.
internal static class DungeonLayoutWorker
{
    internal static Task<DungeonMazeSpawner.ProceduralDungeonSnapshot> Start(
        string zone, uint seed, string instance, IReadOnlyList<string> quests, byte level)
    {
        string[] frozen = quests is null ? null : System.Linq.Enumerable.ToArray(quests);
        return Task.Run(() => DungeonMazeSpawner.GenerateSnapshot(zone, seed, 0, instance, frozen, level));
    }
}
