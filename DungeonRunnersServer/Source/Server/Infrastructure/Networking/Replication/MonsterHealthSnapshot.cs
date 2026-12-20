using DungeonRunners.Combat;

namespace DungeonRunners.Networking.EntitySynchInfo;

// Only an existing replica belonging to the attacker predicts this hit locally.
internal static class PendingOwnerHit
{
    internal static DirectWeaponHit ForWriter(in PendingMonsterBehaviorUpdate update, uint writerTick,
        uint predictionTicks, bool existingOwner)
    {
        uint hit = update.DirectPlayerWeaponHitTick;
        if (!existingOwner || hit == 0 || writerTick < hit)
            return default;

        bool stop = update.Kind == PendingMonsterBehaviorKind.AttackStop;
        if (stop && update.SimulationApplied)
            return default;

        bool visible = stop && update.SimulationApplyTick != 0
            ? writerTick >= update.SimulationApplyTick
            : writerTick - hit >= predictionTicks;
        return visible ? default : update.DirectPlayerHit;
    }
}

internal readonly record struct MonsterHealthSnapshot(uint CurrentHPWire, uint PacketHPWire, string Reason)
{
    public static MonsterHealthSnapshot Capture(Monster monster, uint simulationTick,
        CombatRuntime.EntitySynchInfoVisibilityCutoff cutoff = default, DirectWeaponHit hit = default)
    {
        uint current = monster.CurrentHPWire;
        bool pending = hit.Tick != 0 && hit.Tick <= simulationTick && hit.HealthRevision == monster.HealthRevision &&
            (!cutoff.HasEntityCutoff || cutoff.LastEntityTick < hit.Tick);
        uint packet = HealthWire.PacketHP(current, monster.MaxHPWire, hit.Before, hit.After, pending);
        string reason = $"simulation-current-hp; tick={simulationTick}; runtimeHP={current}";
        if (packet != current)
            reason += $"; client-prelocal-damage; authoritativeHP={current}";
        return new(current, packet, reason);
    }
}
