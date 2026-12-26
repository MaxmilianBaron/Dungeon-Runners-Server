using System;
using System.Collections.Generic;
using System.Linq;
using DungeonRunners.Combat;
using DungeonRunners.Core;
using DungeonRunners.Data;
using DungeonRunners.Utilities;

namespace DungeonRunners.Gameplay
{
    public static partial class DungeonMazeSpawner
    {
        private static List<PathNode> ChooseMarkerSpots(ProceduralDungeonSnapshot snapshot, EncounterMarker marker, SpawnUnit[] units, string key)
        {
            var result = new List<PathNode>();
            PathMap map = snapshot.PathMap;
            if (map == null) return result;
            int halfX = Math.Max(0, marker.SizeFixedX / 2), halfY = Math.Max(0, marker.SizeFixedY / 2);
            int minX = marker.LocalFixedX - halfX, maxX = marker.LocalFixedX + halfX, minY = marker.LocalFixedY - halfY, maxY = marker.LocalFixedY + halfY;
            var min = map.WorldToGridFixed(minX, minY); var max = map.WorldToGridFixed(maxX, maxY);
            var candidates = new List<PathNode>();
            for (int y = min.gridY; y <= max.gridY; y++)
                for (int x = min.gridX; x <= max.gridX; x++)
                {
                    PathNode node = map.GetNodeAt(x, y);
                    if (node == null || !node.IsWalkable || node.WorldFixedX < minX || node.WorldFixedX > maxX || node.WorldFixedY < minY || node.WorldFixedY > maxY) continue;
                    candidates.Add(node);
                }
            var seen = new HashSet<(int, int)>(candidates.Select(node => (node.WorldFixedX, node.WorldFixedY)));
            void AddCandidate(int x, int y)
            {
                if (!seen.Add((x, y))) return;
                PathNode node = map.GetNodeAtWorldFixed(x, y);
                if (node?.IsWalkable != true) return;
                candidates.Add(new PathNode { GridX = node.GridX, GridY = node.GridY,
                    WorldFixedX = x, WorldFixedY = y, HeightFixed = map.GetHeightAtFixed(x, y, marker.LocalFixedZ), ConnectedSpaceId = node.ConnectedSpaceId });
            }
            AddCandidate(marker.LocalFixedX, marker.LocalFixedY);
            int placementStep = units.Length > 16 ? 256 : 5 * 256;
            for (int y = minY; y <= maxY; y += placementStep)
                for (int x = minX; x <= maxX; x += placementStep) AddCandidate(x, y);
            candidates.Sort((a, b) =>
            {
                long ax = (long)a.WorldFixedX - marker.LocalFixedX, ay = (long)a.WorldFixedY - marker.LocalFixedY;
                long bx = (long)b.WorldFixedX - marker.LocalFixedX, by = (long)b.WorldFixedY - marker.LocalFixedY;
                int distance = (ax * ax + ay * ay).CompareTo(bx * bx + by * by);
                if (distance != 0 && units.Length <= 16) return distance;
                int row = a.WorldFixedY.CompareTo(b.WorldFixedY); return row != 0 ? row : a.WorldFixedX.CompareTo(b.WorldFixedX);
            });
            if (candidates.Count > 0)
            {
                int connectedSpace = candidates[0].ConnectedSpaceId;
                candidates.RemoveAll(node => node.ConnectedSpaceId != connectedSpace);
            }
            int groupGap = units.Length is >= 2 and <= 5 && units.All(IsNormalEncounterUnit) ? 5 * 256 : 0;
            if (groupGap > 0)
            {
                uint placementSeed = unchecked((uint)StableSpotSeed(key)) ^ snapshot.LayoutSeed;
                long PlacementScore(PathNode node)
                {
                    long dx = (long)node.WorldFixedX - marker.LocalFixedX, dy = (long)node.WorldFixedY - marker.LocalFixedY;
                    uint variation = unchecked((placementSeed ^ (uint)node.WorldFixedX) * 16777619u ^ (uint)node.WorldFixedY);
                    variation ^= variation >> 16;
                    variation = unchecked(variation * 2246822519u);
                    variation ^= variation >> 13;
                    return dx * dx + dy * dy + variation % (uint)(groupGap * groupGap);
                }
                candidates.Sort((a, b) =>
                {
                    int score = PlacementScore(a).CompareTo(PlacementScore(b));
                    if (score != 0) return score;
                    int row = a.WorldFixedY.CompareTo(b.WorldFixedY);
                    return row != 0 ? row : a.WorldFixedX.CompareTo(b.WorldFixedX);
                });
            }
            var spots = PlacePack(snapshot, candidates, units, halfX, halfY, groupGap);
            // Extra separation is optional, collision radii and reservations are not.
            return groupGap > 0 && spots.Count != units.Length
                ? PlacePack(snapshot, candidates, units, halfX, halfY, 0)
                : spots;
        }

        // A rejected point stays occupied for this radius. Reuse its cursor for
        // equal-size units, while retaining the authored order in the result.
        private static List<PathNode> PlacePack(ProceduralDungeonSnapshot snapshot, List<PathNode> candidates,
            SpawnUnit[] units, int halfX, int halfY, int gap)
        {
            var radii = Array.ConvertAll(units, unit => ResolveSpawnRadius(unit.AuthoredType));
            int[] order = Enumerable.Range(0, units.Length).ToArray();
            if (units.Length > 16)
                order = order.OrderByDescending(index => radii[index]).ToArray();

            var occupied = snapshot.PlacedUnits;
            while (occupied.Count < snapshot.Spawns.Count)
            {
                var spawn = snapshot.Spawns[occupied.Count];
                occupied.Add((spawn.PosFixedX, spawn.PosFixedY, ResolveSpawnRadius(spawn.spawnGcTypeOverride ?? spawn.gcType)));
            }
            var result = new PathNode[units.Length];
            var cursors = new Dictionary<int, int>();
            for (int i = 0; i < order.Length; i++)
            {
                int radius = radii[order[i]];
                int index = cursors.GetValueOrDefault(radius);
                while (index < candidates.Count)
                {
                    var candidate = candidates[index++];
                    if (!SpaceAvailable(candidate, radius, i)) continue;
                    result[order[i]] = candidate;
                    break;
                }
                if (result[order[i]] == null) return result.Where(node => node != null).ToList();
                cursors[radius] = index;
            }
            return result.ToList();

            bool SpaceAvailable(PathNode candidate, int radius, int placed)
            {
                foreach (var region in snapshot.EncounterRegions)
                {
                    if ((long)region.HalfX * region.HalfY >= (long)halfX * halfY) continue;
                    long dx = Math.Max(0L, Math.Abs((long)candidate.WorldFixedX - region.X) - region.HalfX);
                    long dy = Math.Max(0L, Math.Abs((long)candidate.WorldFixedY - region.Y) - region.HalfY);
                    if (dx * dx + dy * dy <= (long)radius * radius) return false;
                }
                for (int j = 0; j < placed; j++)
                {
                    int slot = order[j];
                    if (TooClose(candidate, result[slot].WorldFixedX, result[slot].WorldFixedY, radius + radii[slot] + gap))
                        return false;
                }
                foreach (var unit in occupied)
                    if (TooClose(candidate, unit.X, unit.Y, radius + unit.Radius)) return false;
                foreach (var space in snapshot.ReservedSpaces)
                    if (TooClose(candidate, space.X, space.Y, radius + space.Radius)) return false;
                return !WorldCollision.Instance.TryGetPointBlockerFixed(snapshot.Collision, candidate.WorldFixedX,
                    candidate.WorldFixedY, candidate.HeightFixed, radius, out _);
            }
        }

        private static bool TooClose(PathNode node, int x, int y, int radius)
        {
            long dx = (long)node.WorldFixedX - x, dy = (long)node.WorldFixedY - y;
            return dx * dx + dy * dy <= (long)radius * radius;
        }

        public static int ResolveSpawnRadius(string gcType)
        {
            GCNode node = GCDatabase.Instance.ResolveWithInheritance(gcType);
            return Math.Max(0, (node?.GetChild("Description") ?? node)?.GetFixed32("CollisionRadius", 5 * 256) ?? 5 * 256);
        }
    }
}
