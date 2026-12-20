using System;
using System.Collections.Generic;
using DungeonRunners.Core;
using DungeonRunners.Data;
using DungeonRunners.Engine;

namespace DungeonRunners.Utilities;

// Per map build. Placements share decoded geometry, never position, rotation or mutable path nodes.
internal sealed class PlacementGeometryCache
{
    internal sealed record Shape(CobjData Grid, HybridCollisionObject Native);

    private readonly Dictionary<string, Shape> _byName = new(StringComparer.OrdinalIgnoreCase);

    internal bool TryResolve(string extendsPath, out Shape shape, out bool declared)
    {
        shape = null;
        declared = false;
        if (string.IsNullOrWhiteSpace(extendsPath))
            return false;

        var description = GCDatabase.Instance.ResolveWithInheritance(extendsPath)?.GetChild("Description");
        if (description == null || !description.HasProperty("CollisionObject"))
            return false;

        declared = true;
        string name = description.GetString("CollisionObject")?.Trim();
        if (string.IsNullOrEmpty(name))
            return false;

        if (!_byName.TryGetValue(name, out shape))
        {
            shape = Load(name);
            _byName.Add(name, shape);
        }
        return shape != null;
    }

    private static Shape Load(string name)
    {
        if (!AuthoredSnapshotCatalog.Instance.TryLoadBinaryPayload(4, name, out byte[] bytes, out int index))
            return null;

        var grid = CobjParser.Parse(bytes);
        if (!HybridCollisionObject.TryParse(name, bytes, out var native, out string error))
            Debug.LogError($"[COBJ] parse-failed name='{name}' source='authored.db:type4:entry={index}' error='{error}'");
        return new Shape(grid, native);
    }
}
