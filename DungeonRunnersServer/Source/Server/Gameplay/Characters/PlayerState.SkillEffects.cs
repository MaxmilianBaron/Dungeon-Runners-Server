using System;
using System.Collections.Generic;
using DungeonRunners.Combat;

namespace DungeonRunners.Networking
{
    public partial class PlayerState
    {
        internal int ClosingSpeed;
        internal SpellData ShadowRage;
        internal int ShadowRageLevel;
        internal uint ShadowRageUntil;
        internal int PassiveFearResist { get; set; }
        internal List<PlayerTrigger> SkillTriggers { get; } = new();

        // Both resources keep eight fractional bits. Round once and never spend more mana than available.
        internal static (uint Hit, uint Cost) SplitShieldDamage(uint hit, uint mana, int absorbed, int manaPercent)
        {
            if (mana == 0 || hit == 0 || absorbed <= 0 || manaPercent <= 0)
                return (hit, 0);
            long requested = (long)hit * Math.Min(absorbed, 100) / 100;
            long covered = Math.Min(requested, (long)mana * 100 / manaPercent);
            return (hit - (uint)covered, (uint)((covered * manaPercent + 99) / 100));
        }

        private uint AbsorbWithMana(uint hit)
        {
            if (hit == 0 || _currentManaWire == 0 || _attributeModifiers.Count == 0)
                return hit;
            int absorbed = GetActiveAttributeModifierValue("SHIELD_ABSORBED");
            if (absorbed <= 0)
                return hit;
            var (damage, cost) = SplitShieldDamage(hit, _currentManaWire, absorbed,
                GetActiveAttributeModifierValue("SHIELD_MANA_COST"));
            if (cost > 0)
                SetCurrentMana(_currentManaWire - cost, "ManaShield");
            return damage;
        }
    }
}
