using System.Runtime.CompilerServices;
using DungeonRunners.Combat;
using DungeonRunners.Core;
using DungeonRunners.Gameplay;
using DungeonRunners.Networking;

internal static class CombatTerrainTests
{
    internal static void RunCatalog()
    {
        GaseousBlastTerrain();
        Console.WriteLine("PASS GaseousBlastTerrain");
        KnockdownOnSlope();
        Console.WriteLine("PASS KnockdownOnSlope");
    }

    private static void KnockdownOnSlope()
    {
        const string zone = "dungeon01_level01", instance = "dungeon01_level01_inst402";
        var layout = DungeonMazeSpawner.GenerateSnapshot(zone, 0x037C2B92, instanceKey: instance, generatorLevel: 18);
        var target = new Monster
        {
            ZoneName = zone, InstanceKey = instance, PosFixedX = 144756, PosFixedY = 239446, PosFixedZ = 3039,
            DamageReactionHeadingFixed = 6 << 8, DamageReactionStrength = 150
        };
        var maps = PathMapCatalog.Instance;
        maps.RegisterInstancePathMap(instance, layout.PathMap);
        WorldCollision.Instance.RegisterProceduralInstance(layout.Collision);
        try
        {
            int[] heights = [2992, 2970, 2948, 2930, 3113, 3298, 3684, 4082, 4876, 5679, 6409];
            for (int step = 1; step <= heights.Length; step++)
            {
                AdvanceReaction(CombatRuntime.Instance, target);
                Check(target.PosFixedX == 144756 - 130 * step && target.PosFixedY == 239446 + 1266 * step &&
                    target.PosFixedZ == heights[step - 1],
                    $"Knockdown step {step} reached {target.PosFixedX},{target.PosFixedY},{target.PosFixedZ}");
            }
        }
        finally
        {
            maps.UnregisterInstancePathMap(instance);
            WorldCollision.Instance.ClearInstance(instance);
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "AdvanceMonsterDamageReactionPosition")]
    private static extern void AdvanceReaction(CombatRuntime runtime, Monster monster);

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }

    private static void GaseousBlastTerrain()
    {
        const string zone = "dungeon00_level02", instance = "dungeon00_level02_inst401";
        var layout = DungeonMazeSpawner.GenerateSnapshot(zone, 0xC858A261, instanceKey: instance, generatorLevel: 5);
        var spell = SpellDatabase.GetSpell("skills.generic.PoisonBlastRadius");
        var owner = new RRConnection(1, null, null)
        {
            CurrentZoneName = zone, RuntimeInstanceKey = instance, HasOwnerAckFollowClientPosition = true,
            OwnerAckFollowClientPosFixedX = -57665, OwnerAckFollowClientPosFixedY = -149655,
            OwnerAckFollowClientPosFixedZ = 7474
        };
        var collision = WorldCollision.Instance;
        collision.RegisterProceduralInstance(layout.Collision);
        try
        {
            int z = AreaHeight(null, spell, owner, -57665, -149655, 10290);
            const long rangeSq = 10240L * 10240 >> 8;
            Check(z == 10290 &&
                CombatRuntime.ProjectileFinderDistanceSqFixed8(-50472, -149558, 5530, -57665, -149655, z) == 290648 &&
                CombatRuntime.ProjectileFinderDistanceSqFixed8(-49662, -147540, 4210, -57665, -149655, z) > rangeSq,
                $"Missing ground shifted the blast to {z} and changed the targets");
            Check(AreaHeight(null, spell, owner, -121660, 149738, 10420) == 7605 &&
                AreaHeight(null, spell, owner, -162568, -44827, 257) == -2560,
                "An authored surface must still ground the blast");
        }
        finally { collision.ClearInstance(instance); }
    }

    internal static void GroundedArea()
    {
        var snap = new SpellEffectNodeData { Family = "SpellSnapToGroundEffect", ChanceF32 = 25600 };
        var area = new SpellEffectNodeData { Family = "SpellAOEEffect", ChanceF32 = 25600 };
        var spell = new SpellData { OrderedEffects = [snap, area] };
        var owner = new RRConnection(1, null, null)
        {
            HasOwnerAckFollowClientPosition = true,
            OwnerAckFollowClientPosFixedX = 96029, OwnerAckFollowClientPosFixedY = 65284, OwnerAckFollowClientPosFixedZ = 2559
        };
        int z = AreaHeight(null, spell, owner, 96029, 65284, 5375);
        const long radiusSq = 10240L * 10240 >> 8;
        Check(z == 2559 && CombatRuntime.ProjectileFinderDistanceSqFixed8(94086, 55539, 2559, 96029, 65284, z) <= radiusSq,
            "Grounded area missed a fourth target near the edge");
        spell.OrderedEffects.Reverse();
        z = AreaHeight(null, spell, owner, 96029, 65284, 5375);
        Check(z == 5375 && CombatRuntime.ProjectileFinderDistanceSqFixed8(94086, 55539, 2559, 96029, 65284, z) > radiusSq,
            "A later ground effect changed an earlier area scan");
    }

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "ResolveAreaHeight")]
    private static extern int AreaHeight(GameServer type, SpellData spell, RRConnection owner, int x, int y, int z);
}
