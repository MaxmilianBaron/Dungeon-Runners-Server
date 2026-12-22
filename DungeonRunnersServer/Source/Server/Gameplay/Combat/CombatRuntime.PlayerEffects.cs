using System;
using System.Collections.Generic;
using DungeonRunners.Networking;
using DungeonRunners.Core;
using DungeonRunners.Engine;

namespace DungeonRunners.Combat
{
    internal static class PlayerEffectValues
    {
        internal static Dictionary<string, int> Attributes(SpellModifierData mod, int level, int power)
        {
            var values = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var attribute in mod.Attributes)
            {
                if (string.IsNullOrEmpty(attribute?.Attribute)) continue;
                values.TryGetValue(attribute.Attribute, out int previous);
                values[attribute.Attribute] = checked(previous + attribute.ResolveLevelValue(level, power));
            }
            if (mod.ModifierFamily == "ManaShieldModifier")
            {
                var desc = mod.Description;
                values["SHIELD_ABSORBED"] = (desc.GetFixed32("DamageAbsorbed", 0)
                    + level * desc.GetFixed32("DamageAbsorbedInc", 0)) >> 8;
                values["SHIELD_MANA_COST"] = desc.GetInt("ManaDamageMod", 0);
            }
            return values;
        }

        internal static bool Proc(MersenneTwister rng, int divisor, string source, uint owner)
        {
            if (divisor <= 0) return false;
            if (divisor == 1) return true;
            return rng != null && RngLedger.Generate(rng, "room", "ProcModifier::CheckChance", source, owner)
                % (uint)divisor == 0;
        }

        internal static bool Roll(MersenneTwister rng, int chance, string source)
        {
            if (chance >= 0x6400) return true;
            return chance > 0 && rng != null &&
                RngLedger.Generate(rng, "unitOwnedCombat", source, "SpellEffect::CheckChance") % 0x6464u < (uint)chance;
        }
    }

    public partial class CombatRuntime
    {
        internal void ApplyPlayerSkillModifiers(Monster target, uint owner, SpellData spell, int level, MersenneTwister rng)
        {
            // Check the enclosing spell school once per target, before modifier initialization.
            if (spell.PlayerEffects is { Resistance: { DamageTypeId: > 0 } resistance })
            {
                int casterLevel = GetPlayer(owner)?.PlayerState?.Level ?? 1;
                var result = CheckMonsterDamageResist(target, 3, resistance.DamageTypeId, resistance.ScaleF32,
                    casterLevel, out _, out _, spell.SkillId);
                if (result is DamageResistResult.Immune or DamageResistResult.Resisted) return;
            }

            int power = spell.ResolvePowerLevelF32(level);
            foreach (var mod in spell.ModifierEffects)
            {
                if (mod.ModifierFamily is not ("AttributeModifier" or "CowardiceModifier")
                    || !PlayerEffectValues.Roll(rng, mod.ChanceF32, spell.SkillId)) continue;
                int ticks = mod.ResolveDurationTicks(level);
                if (mod.ModifierFamily == "CowardiceModifier")
                {
                    var values = PlayerEffectValues.Attributes(mod, level, power);
                    values.TryGetValue("SPEEDMOD", out int speedMod);
                    ApplyMonsterCowardiceModifier(null, target, spell.SkillId, mod.EffectId, mod.ModifierId,
                        power, ticks, mod.RemoveOnDeath, FearEffect.AvoidCorners(mod.Description), mod.TerminateWhenHitChance,
                        owner, speedMod);
                    continue;
                }
                var attributes = PlayerEffectValues.Attributes(mod, level, power);
                if (attributes.Count == 0) continue;
                ApplyMonsterAuthoredAttributeModifier(target, mod.ModifierId, attributes, ticks, mod.RemoveOnDeath,
                    mod.StackRule, (uint)power, owner, spell.SkillId, mod.EffectId,
                    (byte)Math.Clamp(level, 1, 255), mod.TerminateWhenHitChance);
            }
        }

        private void HandlePlayerMeleeDefense(Monster attacker, CombatTarget target, MersenneTwister rng,
            bool blocked, uint damage)
        {
            var state = target?.PlayerState;
            if (state == null || attacker == null || !attacker.IsAlive || MonsterUsesProjectileWeapon(attacker)) return;
            if (!blocked)
            {
                if (damage == 0) return;
                int percent = state.GetActiveAttributeModifierValue("MELEE_DAMAGE_REFLECT");
                if (percent <= 0) return;
                uint reflected = (uint)Math.Min(uint.MaxValue, (long)damage * percent / 100);
                if (reflected > 0)
                    ApplyPlayerDamageToMonsterWire(attacker, reflected, "MeleeDamageReflectionBuff",
                        out _, out _, out _, rawDamageWire: reflected, attackerLevel: state.Level, sourceEntityId: target.EntityId);
                return;
            }
            foreach (var trigger in state.SkillTriggers)
            {
                if (trigger.Event != "ON_BLOCK" || !PlayerEffectValues.Proc(rng, trigger.ChanceDivisor, trigger.Effect.SkillId, target.EntityId))
                    continue;
                ApplySpellKnockDownEffectToMonster(rng, attacker, state.Level,
                    trigger.Effect.ResolveSpellKnockDownStrength(trigger.Level), trigger.Effect.SpellKnockDownChanceF32,
                    trigger.Effect.SkillId, target.EntityId);
            }
        }
    }
}
