namespace DungeonRunners.Combat;

internal enum DamageResistResult : byte
{
    None,
    Immune,
    Resisted,
    Vulnerable,
    TypeAbsorb
}

// Fixed8 damage after the target's modifiers. The caller owns resistance draws.
internal struct DamageQueryResult(int damageTakenMod, int damageTypeMod)
{
    public uint AdjustedDamageWire;
    public readonly int DamageTakenMod = damageTakenMod;
    public readonly int DamageTypeMod = damageTypeMod;
    public DamageResistResult Outcome;
    public uint ResistRaw;
    public int ResistChanceWire;

    public readonly string ResultName => Outcome switch
    {
        DamageResistResult.Immune => "IMMUNE",
        DamageResistResult.Resisted => "RESISTED",
        DamageResistResult.Vulnerable => "VULNERABLE",
        DamageResistResult.TypeAbsorb => "TYPE_ABSORB",
        _ => "NONE"
    };

    public static DamageQueryResult ApplyModifiers(uint damageWire, int damageTypeId, int damageTakenMod, int damageTypeMod)
    {
        var result = new DamageQueryResult(damageTakenMod, damageTypeMod)
        {
            AdjustedDamageWire = HealthWire.Scale(damageWire, damageTakenMod)
        };
        if (damageTypeId < 3 || damageTypeId > 7 || damageTypeMod == 100)
            return result;

        result.AdjustedDamageWire = HealthWire.Scale(result.AdjustedDamageWire, damageTypeMod);
        if (damageTypeMod < 1)
            result.Outcome = DamageResistResult.TypeAbsorb;
        return result;
    }

    public static DamageResistResult ResolveResistanceRoll(int chanceWire, int roll)
    {
        if (chanceWire < 0)
            return roll < -chanceWire ? DamageResistResult.Vulnerable : DamageResistResult.None;

        return roll < chanceWire ? DamageResistResult.Resisted : DamageResistResult.None;
    }

    public void ApplyResistance(DamageResistResult outcome, int chanceWire, uint raw)
    {
        Outcome = outcome;
        ResistChanceWire = chanceWire;
        ResistRaw = raw;
        if (outcome is DamageResistResult.Immune or DamageResistResult.Resisted)
            AdjustedDamageWire = 0;
        else if (outcome == DamageResistResult.Vulnerable)
            AdjustedDamageWire = HealthWire.Scale(AdjustedDamageWire, 200);
    }
}
