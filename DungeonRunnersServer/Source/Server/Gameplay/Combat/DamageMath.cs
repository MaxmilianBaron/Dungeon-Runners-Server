using System;

namespace DungeonRunners.Combat;

// Pure fixed8 formulas. The combat runtime owns the order and number of draws.
// Weapon ranges include both endpoints. Spells roll whole HP below the upper bound.
internal static class DamageMath
{
    internal static int FixedMul(int a, int b) => (int)(((long)a * (long)b) >> 8);

    internal static int ResolvePerStatBonus(int stat, int rateF32, int statModF32, int pctMod)
    {
        if (stat < 0) stat = 0;
        int innerMod = (int)(((long)statModF32 * (((pctMod + 100) * 0x10000) / 0x6400)) >> 8);
        if (innerMod < 0) innerMod = 0;
        int scaledRate = (int)(((long)rateF32 * innerMod) >> 8);
        return (int)(((long)(stat << 8) * scaledRate) >> 8) >> 8;
    }

    internal static int RoundFixed32(int f)
    {
        if ((f & 0xFF) > 0x7E) f += 0x100;
        return f & ~0xFF;
    }

    internal static int RollDamageRange(int minDmg, int maxDmg, uint raw)
    {
        uint divisor = unchecked((uint)(maxDmg - minDmg) + 1u);
        return unchecked((int)(raw % divisor + (uint)minDmg));
    }

    internal static int RollSpellDamageRange(int minDmg, int maxDmg, uint raw)
    {
        int minHp = minDmg >> 8;
        int maxHp = maxDmg >> 8;
        if (minHp < 1) minHp = 1;
        if (maxHp < minHp) maxHp = minHp;

        int damageHp = minHp;
        int rangeHp = maxHp - minHp;
        if (rangeHp > 0)
            damageHp = (int)(raw % (uint)rangeHp) + minHp;

        return Math.Max(0x100, damageHp << 8);
    }

    internal static int ResolveHitThreshold(int attackRating, int defenseRating, int attackerLevel, int defenderLevel)
    {
        int attack = Math.Max(0, attackRating);
        int defense = Math.Max(0, defenseRating);
        int chancePercent = attack + defense == 0 ? 0 : (attack * 100) / (attack + defense);
        int threshold = chancePercent << 8;
        int levelDelta = Math.Max(0, Math.Min(110, defenderLevel)) - Math.Max(0, Math.Min(110, attackerLevel));
        threshold -= levelDelta * 0x500;
        if (threshold < 0x0A00) threshold = 0x0A00;
        return threshold;
    }

    internal static void ComputeWeaponDamageRange(int damageLevel, int damageBonus, int damageMod, int weaponDamageF32, int volatilityF32, out int minDamage, out int maxDamage)
    {
        int levelF32 = unchecked((ushort)damageLevel << 8);
        int normalized = FixedMul(unchecked(levelF32 + (damageBonus << 8)), weaponDamageF32);
        normalized = FixedMul(normalized, unchecked(damageMod << 8));
        normalized = (int)(((long)normalized << 8) / 0x6400L);

        int spread = FixedMul(normalized, volatilityF32);
        minDamage = RoundFixed32(unchecked(normalized - spread));
        maxDamage = RoundFixed32(unchecked(normalized + spread));
        if (minDamage < 0x100) minDamage = 0x100;
        if (maxDamage < 0x100) maxDamage = 0x100;
    }
}
