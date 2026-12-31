using System;
using DungeonRunners.Core;
using DungeonRunners.Engine;
using DungeonRunners.Networking;

namespace DungeonRunners.Combat;

public partial class CombatRuntime
{
    private static int ResolveMonsterDamageTypeTakenMod(Monster monster, int damageTypeId)
    {
        if (monster == null) return 100;
        return damageTypeId switch
        {
            3 => monster.FireDamageTakenModPercent + monster.GetActiveAttributeModifierValue("FIRE_DAMAGE_TAKEN_MOD"),
            4 => monster.IceDamageTakenModPercent + monster.GetActiveAttributeModifierValue("ICE_DAMAGE_TAKEN_MOD"),
            5 => monster.PoisonDamageTakenModPercent + monster.GetActiveAttributeModifierValue("POISON_DAMAGE_TAKEN_MOD"),
            6 => monster.ShadowDamageTakenModPercent + monster.GetActiveAttributeModifierValue("SHADOW_DAMAGE_TAKEN_MOD"),
            7 => monster.DivineDamageTakenModPercent + monster.GetActiveAttributeModifierValue("DIVINE_DAMAGE_TAKEN_MOD"),
            _ => 100
        };
    }

    private static bool PassesMonsterSpellEffectResistance(
        Monster source, Monster target, bool hostile, SpellEffectResistance resistance, string effectPath)
    {
        if (!hostile || resistance.DamageTypeId == 0 || ReferenceEquals(source, target))
            return true;

        DamageResistResult result = CheckMonsterDamageResist(
            target, 3, resistance.DamageTypeId, resistance.ScaleF32, source.Level, out _, out _, effectPath);
        return result is not (DamageResistResult.Immune or DamageResistResult.Resisted);
    }

    public bool ResolveSpellDamageResistance(CombatTarget target, int damageTypeId, int attackerLevel, string source, out bool vulnerable, MersenneTwister rng = null)
    {
        DamageResistResult result = target?.Monster is Monster monster
            ? CheckMonsterDamageResist(monster, 3, damageTypeId, 0x100, attackerLevel, out _, out _, source)
            : target?.PlayerState == null || target.PlayerState.HasAnyDamageImmunity || rng == null
                ? DamageResistResult.Immune
                : CheckPlayerDamageResist(target, null, 3, damageTypeId, 0x100, attackerLevel, rng, out _, out _, source);
        vulnerable = result == DamageResistResult.Vulnerable;
        return result != DamageResistResult.Immune && result != DamageResistResult.Resisted;
    }

    private static DamageQueryResult ApplyDamageQueryWire(uint damageWire, Monster monster, int damageTypeId, byte damageKind, string source, int attackerLevel, bool spellEffectResistResolved = false, bool spellEffectVulnerable = false)
    {
        var result = DamageQueryResult.ApplyModifiers(damageWire, damageTypeId,
            monster?.DamageTakenModPercent ?? 100, ResolveMonsterDamageTypeTakenMod(monster, damageTypeId));

        if (result.AdjustedDamageWire == 0 || monster == null)
            return result;

        if (spellEffectResistResolved)
        {
            if (spellEffectVulnerable)
                result.Outcome = DamageResistResult.Vulnerable;
            return result;
        }

        var resist = CheckMonsterDamageResist(monster, damageKind, damageTypeId, 0x100, attackerLevel,
            out int chanceWire, out uint raw, source);
        result.ApplyResistance(resist, chanceWire, raw);
        return result;
    }

    // UnitDesc divides the fixed-point percentage before scaling by level.
    // Division truncates toward zero, the final arithmetic shift rounds down.
    internal static int ResistanceRating(int percentF32, byte level)
        => (int)((long)(percentF32 / 100) * 13 * level >> 8);

    internal static int ResolveResistanceChanceWire(int resistWire, int fixedScale, int attackerLevel,
        int defenderLevel, bool applySpellLevels, bool avatar)
    {
        // Unit::CheckDamageResist truncates the scaled rating before multiplying by 75.
        attackerLevel = Math.Max(1, attackerLevel);
        long scaledResist = ((long)resistWire * fixedScale) >> 8;
        long ratio = (scaledResist << 8) / (attackerLevel * 0x0D00);
        int chance = (int)((ratio * 0x4B00L) >> 8);
        int cap = avatar ? 0x5A00 : 0x6400;
        if (applySpellLevels && chance < 0x6400)
        {
            chance += (defenderLevel - attackerLevel) * 0x500;
            cap = 0x5A00;
            if (chance > 0 && chance < 0x500)
                chance = 0x500;
        }
        return avatar ? Math.Clamp(chance, -0x6400, cap) : Math.Min(chance, cap);
    }

    private static DamageResistResult CheckMonsterDamageResist(Monster monster, byte damageKind, int damageTypeId, int fixedScale, int attackerLevel, out int resistChanceWire, out uint resistRaw, string source)
    {
        resistChanceWire = 0;
        resistRaw = 0;
        if (monster?.Slots == null)
            return DamageResistResult.None;

        if (unchecked(monster.Slots.Get(UnitSlot.DamageImmunity) + monster.GetActiveAttributeModifierValue("DAMAGE_IMMUNITY")) > 0)
        {
            resistChanceWire = 0x6400;
            Debug.LogError($"[DAMAGE-RESIST] target={monster.Name}#{monster.EntityId} result=IMMUNE chance=100.00 raw=0x00000000 damageKind={damageKind} damageTypeId={damageTypeId} source={source ?? "unknown"} sourceFunction=Unit::CheckDamageResist@0x0050B660");
            return DamageResistResult.Immune;
        }

        int resistWire = (monster.Slots.Get(UnitSlot.DamageResist) + monster.GetActiveAttributeModifierValue("DAMAGE_RESIST")) * 0x100;
        if (damageKind == 3)
            resistWire += monster.Slots.Get(UnitSlot.MagicResist) * 0x100;
        resistWire += ResolveMonsterDamageTypeResist(monster, damageTypeId) * 0x100;

        resistChanceWire = ResolveResistanceChanceWire(resistWire, fixedScale, attackerLevel, monster.Level,
            applySpellLevels: damageKind == 3 && monster.UnitDescIsAlive, avatar: false);
        if (resistChanceWire >= 0x6400)
            return DamageResistResult.Immune;

        MersenneTwister rng = monster.Rng;
        if (rng == null)
        {
            Debug.LogError($"[DAMAGE-RESIST] target={monster.Name}#{monster.EntityId} result=NO_RNG chance={resistChanceWire / 256f:F2} raw=0x00000000 damageKind={damageKind} damageTypeId={damageTypeId} source={source ?? "unknown"} reason=missing-unit-owned-rng sourceFunction=Unit::CheckDamageResist@0x0050B660");
            return DamageResistResult.None;
        }

        resistRaw = RngLedger.Generate(rng, "unitOwnedCombat", "Unit::CheckDamageResist", $"{monster.Name}#{monster.EntityId}");
        int roll = (int)(resistRaw % 0x6400);
        var result = DamageQueryResult.ResolveResistanceRoll(resistChanceWire, roll);
        Debug.LogError($"[DAMAGE-RESIST] target={monster.Name}#{monster.EntityId} result={result.ToString().ToUpperInvariant()} chance={resistChanceWire / 256f:F2} roll={roll / 256f:F2} raw=0x{resistRaw:X8} damageKind={damageKind} damageTypeId={damageTypeId} source={source ?? "unknown"} rngPos={rng.CallsSinceReseed} sourceFunction=Unit::CheckDamageResist@0x0050B660");
        return result;
    }

    private static int ResolveMonsterDamageTypeResist(Monster monster, int damageTypeId)
    {
        if (monster?.Slots == null) return 0;
        return damageTypeId switch
        {
            0 => monster.Slots.Get(UnitSlot.CrushingResist),
            1 => monster.Slots.Get(UnitSlot.PiercingResist),
            2 => monster.Slots.Get(UnitSlot.SlashingResist),
            3 => monster.Slots.Get(UnitSlot.FireResist) + monster.GetActiveAttributeModifierValue("FIRE_DAMAGE_RESIST"),
            4 => monster.Slots.Get(UnitSlot.IceResist),
            5 => monster.Slots.Get(UnitSlot.PoisonResist) + monster.GetActiveAttributeModifierValue("POISON_DAMAGE_RESIST"),
            6 => monster.Slots.Get(UnitSlot.ShadowResist),
            7 => monster.Slots.Get(UnitSlot.DivineResist),
            _ => 0
        };
    }


    private static DamageQueryResult ApplyPlayerDamageQueryWire(uint damageWire, CombatTarget target, Monster attacker, int damageTypeId, byte damageKind, string source, int attackerLevel, MersenneTwister rng, bool resistable)
    {
        if (target?.Monster != null)
            return ApplyDamageQueryWire(damageWire, target.Monster, damageTypeId, damageKind, source, attackerLevel,
                spellEffectResistResolved: !resistable);
        PlayerState state = target?.PlayerState;
        int damageTakenMod = state?.DamageTakenMod ?? 100;
        int damageTypeMod = ResolvePlayerDamageTypeTakenMod(state, damageTypeId);
        if (state != null && state.HasAnyDamageImmunity)
        {
            Debug.LogError($"[DAMAGE-RESIST] target={target.Name}#{target.EntityId} result=IMMUNE chance=100.00 raw=0x00000000 damageKind={damageKind} damageTypeId={damageTypeId} source={source ?? "unknown"} sourceFunction=Unit::CheckDamageResist@0x0050B660 target=Avatar");
            return new DamageQueryResult(damageTakenMod, damageTypeMod)
            {
                Outcome = DamageResistResult.Immune,
                ResistChanceWire = 0x6400
            };
        }

        var result = DamageQueryResult.ApplyModifiers(damageWire, damageTypeId, damageTakenMod, damageTypeMod);
        if (result.AdjustedDamageWire == 0 || target == null || !resistable)
            return result;

        var resist = CheckPlayerDamageResist(target, attacker, damageKind, damageTypeId, 0x100,
            attackerLevel, rng, out int chanceWire, out uint raw, source);
        result.ApplyResistance(resist, chanceWire, raw);
        return result;
    }

    private static DamageResistResult CheckPlayerDamageResist(CombatTarget target, Monster attacker, byte damageKind, int damageTypeId, int fixedScale, int attackerLevel, MersenneTwister rng, out int resistChanceWire, out uint resistRaw, string source)
    {
        resistChanceWire = 0;
        resistRaw = 0;
        PlayerState state = target?.PlayerState;
        if (state == null)
            return DamageResistResult.None;

        int resistWire = GetEquipmentStatSum(state, "DAMAGE_RESIST", "DAMAGERESIST") * 0x100;
        if (damageKind == 3)
            resistWire += GetEquipmentStatSum(state, "MAGIC_DAMAGE_RESIST", "MAGIC_RESIST", "MAGICDAMAGERESIST", "MAGICRESIST") * 0x100;
        resistWire += ResolvePlayerDamageTypeResist(state, damageTypeId) * 0x100;

        resistChanceWire = ResolveResistanceChanceWire(resistWire, fixedScale, attackerLevel, target.Level,
            applySpellLevels: damageKind == 3 && attacker != null, avatar: true);

        if (rng == null)
        {
            Debug.LogError($"[DAMAGE-RESIST] target={target.Name}#{target.EntityId} result=NO_RNG chance={resistChanceWire / 256f:F2} raw=0x00000000 damageKind={damageKind} damageTypeId={damageTypeId} source={source ?? "unknown"} reason=missing-world-rng sourceFunction=Unit::CheckDamageResist@0x0050B660 target=Avatar attacker={attacker?.Name ?? "unknown"}#{attacker?.EntityId ?? 0}");
            return DamageResistResult.None;
        }

        resistRaw = RngLedger.Generate(rng, "unitOwnedCombat", "Unit::CheckDamageResist", $"{target.Name}#{target.EntityId}");
        int roll = (int)(resistRaw % 0x6400);
        var result = DamageQueryResult.ResolveResistanceRoll(resistChanceWire, roll);
        Debug.LogError($"[DAMAGE-RESIST] target={target.Name}#{target.EntityId} result={result.ToString().ToUpperInvariant()} chance={resistChanceWire / 256f:F2} roll={roll / 256f:F2} raw=0x{resistRaw:X8} damageKind={damageKind} damageTypeId={damageTypeId} source={source ?? "unknown"} rngPos={rng.CallsSinceReseed} sourceFunction=Unit::CheckDamageResist@0x0050B660 target=Avatar attacker={attacker?.Name ?? "unknown"}#{attacker?.EntityId ?? 0}");
        return result;
    }

    private static int ResolvePlayerDamageTypeResist(PlayerState state, int damageTypeId)
    {
        int authoredModifier = damageTypeId switch
        {
            0 => state?.GetActiveAttributeModifierValue("CRUSHING_DAMAGE_RESIST") ?? 0,
            1 => state?.GetActiveAttributeModifierValue("PIERCING_DAMAGE_RESIST") ?? 0,
            2 => state?.GetActiveAttributeModifierValue("SLASHING_DAMAGE_RESIST") ?? 0,
            3 => state?.GetActiveAttributeModifierValue("FIRE_DAMAGE_RESIST") ?? 0,
            4 => state?.GetActiveAttributeModifierValue("ICE_DAMAGE_RESIST") ?? 0,
            5 => state?.GetActiveAttributeModifierValue("POISON_DAMAGE_RESIST") ?? 0,
            6 => state?.GetActiveAttributeModifierValue("SHADOW_DAMAGE_RESIST") ?? 0,
            7 => state?.GetActiveAttributeModifierValue("DIVINE_DAMAGE_RESIST") ?? 0,
            _ => 0
        };
        return authoredModifier + (damageTypeId switch
        {
            0 => GetEquipmentStatSum(state, "CRUSHING_DAMAGE_RESIST", "CRUSHINGDAMAGERESIST"),
            1 => GetEquipmentStatSum(state, "PIERCING_DAMAGE_RESIST", "PIERCINGDAMAGERESIST"),
            2 => GetEquipmentStatSum(state, "SLASHING_DAMAGE_RESIST", "SLASHINGDAMAGERESIST"),
            3 => GetEquipmentStatSum(state, "FIRE_DAMAGE_RESIST", "FIREDAMAGERESIST"),
            4 => GetEquipmentStatSum(state, "ICE_DAMAGE_RESIST", "ICEDAMAGERESIST", "COLD_DAMAGE_RESIST", "COLDDAMAGERESIST"),
            5 => GetEquipmentStatSum(state, "POISON_DAMAGE_RESIST", "POISONDAMAGERESIST"),
            6 => GetEquipmentStatSum(state, "SHADOW_DAMAGE_RESIST", "SHADOWDAMAGERESIST"),
            7 => GetEquipmentStatSum(state, "DIVINE_DAMAGE_RESIST", "DIVINEDAMAGERESIST"),
            _ => 0
        });
    }

    private static int ResolvePlayerDamageTypeTakenMod(PlayerState state, int damageTypeId)
    {
        int mod = damageTypeId switch
        {
            3 => GetEquipmentStatSum(state, "FIRE_DAMAGE_TAKEN_MOD", "FIREDAMAGETAKENMOD"),
            4 => GetEquipmentStatSum(state, "ICE_DAMAGE_TAKEN_MOD", "ICEDAMAGETAKENMOD", "COLD_DAMAGE_TAKEN_MOD", "COLDDAMAGETAKENMOD"),
            5 => GetEquipmentStatSum(state, "POISON_DAMAGE_TAKEN_MOD", "POISONDAMAGETAKENMOD"),
            6 => GetEquipmentStatSum(state, "SHADOW_DAMAGE_TAKEN_MOD", "SHADOWDAMAGETAKENMOD"),
            7 => GetEquipmentStatSum(state, "DIVINE_DAMAGE_TAKEN_MOD", "DIVINEDAMAGETAKENMOD"),
            _ => 0
        };
        return 100 + mod;
    }

    private static int DamageResistLogCode(DamageQueryResult query)
    {
        return query.Outcome switch
        {
            DamageResistResult.None => 0,
            DamageResistResult.Vulnerable => 3,
            _ => 1
        };
    }
}
