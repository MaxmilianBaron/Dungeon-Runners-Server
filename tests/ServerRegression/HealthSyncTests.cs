using DungeonRunners.Combat;
using DungeonRunners.Networking;
using DungeonRunners.Networking.EntitySynchInfo;

internal static class HealthSyncTests
{
    private static void Require(bool ok, string error)
    {
        if (!ok) throw new InvalidOperationException(error);
    }

    public static void RegenerationEpoch()
    {
        Require(UnitRegeneration.Delta(352256, 2, 8, true) == 939, "Potion tick rounded incorrectly");
        Require(UnitRegeneration.Delta(352256, 2, -2, true) == -234, "Bleed must truncate toward zero");
        Require(UnitRegeneration.Delta(uint.MaxValue, int.MaxValue, int.MaxValue, false) == int.MaxValue,
            "Extreme regeneration overflowed before saturation");
        Require(HealthWire.Shift(352166, 352256, 939) == 352256 &&
                HealthWire.Shift(90, 352256, -234) == 0 &&
                HealthWire.Shift(uint.MaxValue, uint.MaxValue, int.MaxValue) == uint.MaxValue,
            "Signed HP adjustment wrapped");
        var clock = new UnitRegenClock();
        Require(clock.TryAdvance(30, out int elapsed) && elapsed == 0, "Avatar received retroactive healing");
        Require(clock.TryAdvance(33, out elapsed) && elapsed == 3, "Missing elapsed ticks");
        Require(!clock.TryAdvance(31, out _) && !clock.TryAdvance(33, out _), "Stale interval accepted");
        Require(clock.TryAdvance(34, out elapsed) && elapsed == 1, "Stale sample rewound the clock");
        var monster = new Monster { HealthCooldown = 300, ManaCooldown = 150 };
        Require(monster.RegenClock.TryAdvance(30, out elapsed, includeFirstTick: true) && elapsed == 1,
            "Monster did not receive its first unit update");
        monster.ResetRegeneration(1);
        Require(monster.HealthCooldown == 0 && monster.ManaCooldown == 0, "Cooldown leaked across a respawn");
        Require(!monster.RegenClock.TryAdvance(1, out _) && monster.RegenClock.TryAdvance(2, out elapsed) && elapsed == 1,
            "Respawn did not re-anchor the unit clock");
        Require(HealthWire.Elapsed(uint.MaxValue, 0) == 0 && HealthWire.Elapsed(0, uint.MaxValue) == int.MaxValue,
            "A reversed tick wrapped or elapsed time was truncated");
    }

    public static void OwnerPrediction()
    {
        var monster = new Monster { CurrentHPWire = 23836, MaxHPWire = 58624 };
        var update = new PendingMonsterBehaviorUpdate
        {
            Kind = PendingMonsterBehaviorKind.Attack,
            DirectPlayerHit = new(100, 58624, 23836, monster.HealthRevision)
        };
        var cutoff = new CombatRuntime.EntitySynchInfoVisibilityCutoff { HasEntityCutoff = true, LastEntityTick = 99 };
        uint Packet(uint writer, bool owner = true) => MonsterHealthSnapshot.Capture(monster, writer, cutoff,
            PendingOwnerHit.ForWriter(update, writer, 4, owner)).PacketHPWire;
        Require(Packet(99) == 23836 && Packet(100) == 58624 && Packet(103) == 58624 && Packet(104) == 23836,
            "Owner prediction window shifted");
        Require(Packet(100, false) == 23836, "Another replica received the owner's pre-hit HP");
        update.Kind = PendingMonsterBehaviorKind.AttackStop;
        update.SimulationApplyTick = 102;
        Require(Packet(101) == 58624 && Packet(102) == 23836, "Attack stop ignored the apply tick");
        update.SimulationApplied = true;
        Require(Packet(101) == 23836, "Applied stop replayed historical HP");
        update.SimulationApplied = false;
        monster.CurrentHPWire = 23836;
        Require(Packet(101) == 58624, "Writing unchanged HP invalidated a pending hit");
        monster.CurrentHPWire = 22836;
        monster.CurrentHPWire = 23836;
        Require(Packet(101) == 23836, "Damage and healing replayed a superseded hit");
        monster.CurrentHPWire = 0;
        Require(Packet(101) == 0, "A second hit resurrected a dead replica");
        monster.CurrentHPWire = 23876;
        Require(Packet(101) == 23876, "A stale hit overwrote regeneration");
        monster.CurrentHPWire = 23836;
        update.DirectPlayerHit = new(100, 58624, 23836, monster.HealthRevision);
        cutoff.LastEntityTick = 100;
        Require(Packet(101) == 23836 && monster.CurrentHPWire == 23836, "Completed hit was applied twice");
    }

    public static void SmallHealthDomain()
    {
        // Match the health domain of HealthSync.tla, including overkill and intervening effects.
        const uint maximum = 5;
        for (uint before = 1; before <= maximum; before++)
        for (uint damage = 1; damage <= maximum + 1; damage++)
        for (uint current = 0; current <= maximum; current++)
        {
            uint after = HealthWire.AfterDamage(before, damage);
            uint expected = current > 0 && current == after ? before : current;
            Require(HealthWire.PacketHP(current, maximum, before, after, true) == expected &&
                    HealthWire.PacketHP(current, maximum, before, after, false) == current, "Invalid HP replica");
        }
        foreach (uint value in new uint[] { 0, 1, 255, 256, 350288, int.MaxValue, uint.MaxValue })
        foreach (int percent in new[] { int.MinValue, -1, 0, 1, 99, 100, 101, 200, int.MaxValue })
        {
            decimal expected = Math.Clamp(decimal.Truncate((decimal)value * percent / 100), 0, uint.MaxValue);
            Require(HealthWire.Scale(value, percent) == expected, "Fixed8 scaling rounded or overflowed");
        }
    }
}
