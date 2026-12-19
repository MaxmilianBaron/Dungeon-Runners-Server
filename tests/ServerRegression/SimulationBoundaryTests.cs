using DungeonRunners.Combat;
using DungeonRunners.Gameplay;
using DungeonRunners.Networking.EntitySynchInfo;

internal static class SimulationBoundaryTests
{
    internal static void DungeonRetention()
    {
        var rooms = new SoloDungeonRegistry();
        const uint start = uint.MaxValue - 100;
        uint id = rooms.Create("hero:forest", start);
        uint last = unchecked(start + SoloDungeonRegistry.RetentionTicks);
        if (rooms.IsExpired("hero:forest", last) || !rooms.IsExpired("hero:forest", last + 1))
            throw new InvalidOperationException("Incorrect expiry across tick rollover");
        rooms.Touch("Hero:Forest", last);
        if (!rooms.TryGet("hero:forest", out uint current) || current != id || rooms.IsExpired("hero:forest", last + 1))
            throw new InvalidOperationException("Re-entry changed room identity");
        rooms.Remove("hero:forest");
        if (rooms.Touch("hero:forest", last) || rooms.Create("hero:forest", last) == id)
            throw new InvalidOperationException("Reset resurrected the old room");
    }

    internal static void ComponentReassignment()
    {
        var owners = new ComponentOwnerIndex();
        owners.Register(12, 100, EntitySynchInfoOwnerKind.PlayerAvatar);
        owners.Register(13, 100, EntitySynchInfoOwnerKind.NonUnit);
        owners.Register(12, 200, EntitySynchInfoOwnerKind.Monster);
        owners.Register(12, 200, EntitySynchInfoOwnerKind.Monster);
        owners.RemoveOwner(100);
        if (owners.TryGet(13, out _) || !owners.TryGet(12, out var current)
            || current.EntityId != 200 || current.Kind != EntitySynchInfoOwnerKind.Monster)
            throw new InvalidOperationException("Old owner removed a reassigned component");
        owners.RemoveOwner(200);
        if (owners.TryGet(12, out _)) throw new InvalidOperationException("Component survived owner removal");
    }

    internal static void DamageBoundaries()
    {
        if (DamageMath.RollDamageRange(256, 512, 256) != 512
            || DamageMath.RollSpellDamageRange(256, 512, 256) != 256
            || DamageMath.RoundFixed32(126) != 0 || DamageMath.RoundFixed32(127) != 256
            || DamageResolver.ResolveWeaponDamage(null).DamageWire != 0)
            throw new InvalidOperationException("Weapon or spell fixed8 boundary changed");
    }

    internal static void SearchBoundaries()
    {
        var reversed = new SearchRange(10 << 8, 8 << 8);
        var flat = new SearchRange(512, 512);
        if (reversed.Span != uint.MaxValue - 1 || reversed.Sample(5) != 15 << 8
            || flat.Sample(uint.MaxValue) != 512 || flat.Score(512, int.MaxValue, 0, int.MinValue, 0) != 256)
            throw new InvalidOperationException("Changed search sampling or score saturation");
    }

    internal static void MovementArrival()
    {
        foreach (bool moving in new[] { false, true })
        {
            UnitMover.StepTowardFixedHeading(0, 0, 123, 300, 400, 500, 60, moving,
                out int x, out int y, out int heading, out bool arrived);
            if (!arrived || x != 300 || y != 400 || heading != 123)
                throw new InvalidOperationException("Exact final step turned or overshot");
        }
    }
}
