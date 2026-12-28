using static DungeonRunners.Combat.DamageMath;

namespace DungeonRunners.Combat;

internal static class WeaponDamageRoll
{
    internal static WeaponDamageResult Resolve(WeaponDamageInput input, bool isSpellEffect, bool pvp)
    {
        if (input == null) return new WeaponDamageResult();
        var result = DescribeAttack(input, isSpellEffect);
        if (input.Rng == null)
        {
            result.Type = AttackResultType.Miss;
            result.ResultName = "NO-RNG";
            return result;
        }

        RollContact(input, result, pvp);
        if (!result.IsHit || result.IsBlocked)
        {
            result.Type = result.IsBlocked ? AttackResultType.Block : AttackResultType.Miss;
            result.ResultName = result.IsBlocked ? "BLOCK" : "MISS";
        }
        else
        {
            RollDamage(input, result);
        }
        result.RoomRngAfter = input.Rng.CallsSinceReseed;
        return result;
    }

    private static WeaponDamageResult DescribeAttack(WeaponDamageInput input, bool isSpellEffect)
    {
        var result = new WeaponDamageResult();
        result.AttackRating = input.AttackRating;
        result.DefenseRating = input.DefenseRating;
        result.AttackerLevel = input.AttackerLevel;
        result.DefenderLevel = input.DefenderLevel;
        // Weapon::applyDamage disables shield blocks for a HitContext with a spell effect.
        // Both paths still draw the block roll before deciding whether to roll damage.
        result.BlockChance = isSpellEffect ? 0 : input.BlockChance;
        result.DamageLevel = input.DamageLevel;
        result.DamageBonus = input.DamageBonus;
        result.DamageMod = input.DamageMod;
        result.WeaponClassId = input.WeaponClassId;
        result.DamageTypeId = input.DamageTypeId;
        result.WeaponDamageF32 = input.WeaponDamageF32;
        result.WeaponVolatilityF32 = input.WeaponVolatilityF32;
        result.CritThreshold = input.CritThreshold;
        result.CritDamagePercent = input.CritDamagePercent;
        result.AttackerState = input.AttackerState;
        return result;
    }

    private static void RollContact(WeaponDamageInput input, WeaponDamageResult result, bool pvp)
    {
        result.HitThreshold = HealthWire.ContactThreshold(
            input.AttackRating,
            input.DefenseRating,
            input.AttackerLevel,
            input.IgnoreLevelDifference ? input.AttackerLevel : input.DefenderLevel, pvp);

        uint? combatEntityId = input.AttackerEntityId ?? input.DefenderEntityId;
        result.HitRaw = RngLedger.Generate(input.Rng, "unitOwnedCombat", $"{input.Source ?? "Weapon::applyDamage"}:hit", "Weapon::applyDamage", combatEntityId, input.AttackerEntityId, input.DefenderEntityId);
        result.HitRoll = HealthWire.ContactRoll(result.HitRaw);

        result.BlockRaw = RngLedger.Generate(input.Rng, "unitOwnedCombat", $"{input.Source ?? "Weapon::applyDamage"}:block", "Weapon::applyDamage", combatEntityId, input.AttackerEntityId, input.DefenderEntityId);
        result.BlockRoll = HealthWire.ShieldRoll(result.BlockRaw);

        result.IsHit = result.HitRoll < result.HitThreshold;
        result.IsBlocked = result.IsHit && result.BlockRoll < result.BlockChance;
    }

    private static void RollDamage(WeaponDamageInput input, WeaponDamageResult result)
    {
        ComputeWeaponDamageRange(
            input.DamageLevel,
            input.DamageBonus,
            input.DamageMod,
            input.WeaponDamageF32,
            input.WeaponVolatilityF32,
            out int minDamage,
            out int maxDamage);
        result.MinDamageF32 = minDamage;
        result.MaxDamageF32 = maxDamage;

        uint? combatEntityId = input.AttackerEntityId ?? input.DefenderEntityId;
        result.DamageRaw = RngLedger.Generate(input.Rng, "unitOwnedCombat", $"{input.Source ?? "Weapon::applyDamage"}:damage", "Weapon::computeDamage", combatEntityId, input.AttackerEntityId, input.DefenderEntityId);
        uint damage = unchecked((uint)RollDamageRange(minDamage, maxDamage, result.DamageRaw));

        if (input.CritThreshold > 0 && result.HitRoll < input.CritThreshold)
        {
            result.IsCritical = true;
            damage = unchecked(damage * (uint)input.CritDamagePercent) / 100u;
        }
        if (damage < 0x100) damage = 0x100;

        result.DamageF32 = unchecked((int)damage);
        result.DamageWire = damage;
        result.Type = result.IsCritical ? AttackResultType.Critical : AttackResultType.Hit;
        result.ResultName = result.IsCritical ? "CRIT" : "HIT";
    }
}
