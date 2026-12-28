using DungeonRunners.Data;
using System;
using System.IO;

namespace DungeonRunners.Gameplay
{
    public static class PvpBalance
    {
        public const int DamageRemapLevel = 101;
        public const int MaxHealthReferenceLevel = 100;

        public static uint RemapDamageWire(uint damageWire, int damageModPercent, byte damageKind, int sourceLevel)
        {
            if (damageWire == 0) return 0;
            uint scaled = Combat.HealthWire.Scale(damageWire, damageModPercent);
            if (damageKind is < 1 or > 3) return scaled;

            string curveName = damageKind == 3 ? "MaxSkillDamage" : "MaxWeaponDamage";
            int source = GCDatabase.Instance.RequireCurveValueFixed32(curveName, sourceLevel);
            int target = GCDatabase.Instance.RequireCurveValueFixed32(curveName, DamageRemapLevel);
            if (source <= 0 || target <= 0)
                throw new InvalidDataException($"Tables.{curveName} contains a non-positive PvP remap value");
            return Combat.HealthWire.PvpCurve(scaled, source, target);
        }

        public static int RemapDefenseRating(int defenseRating, int attackerLevel, int defenderLevel)
        {
            int averageCurveF32 = GCDatabase.Instance.RequireCurveValueFixed32("AveragePlayerDefenseRating", defenderLevel);
            int pvpCurveF32 = GCDatabase.Instance.RequireCurveValueFixed32("PvPDefenseRating", attackerLevel);
            if (averageCurveF32 <= 0 || pvpCurveF32 <= 0)
                throw new InvalidDataException("PvP defense tables contain a non-positive remap value");

            return Combat.HealthWire.PvpDefense(defenseRating, averageCurveF32, pvpCurveF32);
        }

        public static uint RemapMaxHealthWire(uint maxHealthWire, int playerLevel)
        {
            int maxHealth = (int)(maxHealthWire >> 8);
            if (maxHealth <= 0)
                return 0;

            int levelCurveF32 = GCDatabase.Instance.RequireCurveValueFixed32("MaxHealth", playerLevel);
            int referenceCurveF32 = GCDatabase.Instance.RequireCurveValueFixed32("MaxHealth", MaxHealthReferenceLevel);
            if (levelCurveF32 <= 0 || referenceCurveF32 <= 0)
                throw new InvalidDataException("Tables.MaxHealth contains a non-positive PvP remap value");

            long maxHealthF32 = (long)maxHealth << 8;
            long ratioF32 = (maxHealthF32 << 8) / levelCurveF32;
            long remappedF32 = ((ratioF32 + 1) * referenceCurveF32) >> 8;
            remappedF32 = (remappedF32 * 0x200L) >> 8;
            long remappedHealth = remappedF32 >> 8;
            if (remappedHealth <= 0)
                return 0;
            if (remappedHealth >= 0xFFFFFFL)
                return uint.MaxValue & 0xFFFFFF00u;
            return (uint)remappedHealth << 8;
        }
    }
}
